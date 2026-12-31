using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Services;
using KfChatDotNetBot.Settings;

namespace KfChatDotNetBot.Commands.Kasino;

[KasinoCommand][WagerCommand]
public class Keno2Command : ICommand
{
    public List<Regex> Patterns => [
        // [difficulty] <amount> [numbers] [custom | skew token]
        new Regex(@"^keno2(?: (?<difficulty>classic|low|medium|high))? (?<amount>\d+(?:\.\d+)?)(?: (?<numbers>\d+))?(?: (?<skew>custom|[bg](?::\d+(?:\.\d+)?(?:e[+-]?\d+)?)+))?$", RegexOptions.IgnoreCase),
        new Regex("^keno2", RegexOptions.IgnoreCase)
    ];
    
    public string? HelpText => "!keno2 [difficulty(optional, default high)] [bet amount] [numbers to pick(optional, default 10)] [custom or skew token(optional)]";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(60);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 3,
        Window = TimeSpan.FromSeconds(10)
    };

    private CancellationToken _ct;
    private const decimal BaseEv = 0.98m;
    private decimal HOUSE_EDGE = BaseEv;
    private const double MinDiff = 1e-9;
    private const double MaxDiff = 10;
    private const double MaxMaxWin = 10000;
    private const int Rows = 5;
    private const int Cols = 8;
    private const string PlayerNumberDisplay = "⬜";
    private const string CasinoNumberDisplay = "🟠";
    private const string MatchRevealDisplay = "💠";
    private const string BlankSpaceDisplay = "⬛";

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments,
        CancellationToken ctx)
    {
        _ct = ctx;
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoGameDisabledMessageCleanupDelay, BuiltIn.Keys.KasinoKenoCleanupDelay,
            BuiltIn.Keys.KasinoKenoFrameDelay, BuiltIn.Keys.KasinoKeno2Enabled, BuiltIn.Keys.KasinoKeno2Size,
            BuiltIn.Keys.KiwiFarmsGreenColor, BuiltIn.Keys.KiwiFarmsRedColor
        ]);
        
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }

        if (!settings[BuiltIn.Keys.KasinoKeno2Enabled].ToBoolean())
        {
            var gameDisabledCleanupDelay =
                TimeSpan.FromMilliseconds(settings[BuiltIn.Keys.KasinoGameDisabledMessageCleanupDelay].ToType<int>());
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, keno2 is currently disabled.", autoDeleteAfter: gameDisabledCleanupDelay);
            return;
        }
        
        var cleanupDelay = TimeSpan.FromMilliseconds(settings[BuiltIn.Keys.KasinoKenoCleanupDelay].ToType<int>());

        if (!arguments.TryGetValue("amount", out var amount)) //if user just enters !keno2
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, not enough arguments. !keno2 <optional difficulty: classic/low/medium/high> <wager> <optional number of numbers to pick, default 10> <optional skew>. Create a skew - Cecil Tool: https://bossmanjack.net/cecil.html", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        var difficulty = arguments.TryGetValue("difficulty", out var difficultyArg) && difficultyArg.Success ? difficultyArg.Value : "high";
        var picks = 10;
        if (arguments.TryGetValue("numbers", out var userNumbers) && userNumbers.Success &&
            (!int.TryParse(userNumbers.Value, out picks) || picks is < 1 or > 10))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, you can only pick numbers from 1 - 10", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        
        var wager = Convert.ToDecimal(amount.Value, CultureInfo.InvariantCulture);
        if (wager == 0)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you have to wager more than {await wager.FormatKasinoCurrencyAsync()}",
                autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        if (gambler.Balance < wager)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, your balance of {await gambler.Balance.FormatKasinoCurrencyAsync()} isn't enough for this wager.", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        //Kasino Shop Stuff
        if (botInstance.BotServices.KasinoShop != null)
        {
            await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
            HOUSE_EDGE += botInstance.BotServices.KasinoShop.Gambler_Profiles[user.KfId].GetHouseEdgeModifier(wager);
        }
        HOUSE_EDGE = Math.Max(HOUSE_EDGE, 0.001m);
        var payouts = KenoPayouts.GetRow(difficulty, picks);
        var odds = KenoPayouts.GetOdds(picks);
        KenoSkew skew = new KenoSkew(payouts, odds);
        if (arguments.TryGetValue("skew", out var skewArg) && skewArg.Success)
        {
            var userSkew = Skew.FromToken(skewArg.Value);
            if (userSkew is BetaSkew b)
            {
                if (b.MaxWin > MaxMaxWin)
                {
                    await botInstance.SendChatMessageAsync(
                        $"{user.FormatUsername()}, maximum max win is {MaxMaxWin}, update your skew.",
                        autoDeleteAfter: cleanupDelay);
                    RateLimitService.RemoveMostRecentEntry(user, this);
                    return;
                }
                //checks to make sure there is a net positive payout below your max win value, or else every single game you played with that skew would be a loss
                if (!payouts.Any(p => p > 1 && p <= b.MaxWin))
                {
                    await botInstance.SendChatMessageAsync(
                        $"{user.FormatUsername()}, your skew's max win of {b.MaxWin} is too low for this keno table, whose minimum win is {payouts.Where(p => p > 1).Min()}x, so it would be impossible to win. Increase your skew's max win to greater than this amount.", autoDeleteAfter: cleanupDelay);
                    RateLimitService.RemoveMostRecentEntry(user, this);
                    return;
                }
            }

            if (userSkew.Weight > MaxDiff || userSkew.Weight < MinDiff)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, difficulty must be between {MinDiff} and {MaxDiff}.", autoDeleteAfter: cleanupDelay);
                RateLimitService.RemoveMostRecentEntry(user, this);
                return;
            }
            //skew has been checked to be valid, now update from the natural keno skew to the one based on the users skew
            skew = KenoSkew.FromSkew(userSkew, payouts, odds);
        }

        skew.Rig((double)HOUSE_EDGE, 0);
        
        
        var payoutMulti = Cecil.Consult(skew); 
        
        
        //now need to turn this into a board

        int matchCount = PickMatchCount(payoutMulti, payouts, odds, gambler);
        var (playerPicks, casinoPicks) = BuildBoard(picks, matchCount, gambler);
        int frame = 0;
        //first frame is board with only your picks
        var msg = await botInstance.SendChatMessageAsync(GetKenoBoard((playerPicks, casinoPicks), frame) + user.FormatUsername());
        var sent = await botInstance.WaitForChatMessageAsync(msg, patience: TimeSpan.FromSeconds(30), ct: _ct);
        
        if (!sent || msg.ChatMessageUuid == null)
        {
            throw new Exception($"_kenoTable chat message ID never got populated. Tracker status is: {msg?.Status}");
        }

        string lastframe = "";
        //next frames add casino picks one by one
        for (frame = 1; frame <= 10; frame++)
        {
            _ = botInstance.KfClient.EditMessageAsync(msg.ChatMessageUuid, GetKenoBoard((playerPicks, casinoPicks), frame) + user.FormatUsername());
            await Task.Delay(TimeSpan.FromSeconds(0.2));
            if (frame == 10)
            {
                //save the final frame
                lastframe = GetKenoBoard((playerPicks, casinoPicks), frame) + user.FormatUsername();
            }
        }
        //now game is displaying final frame
        await botInstance.KfClient.EditMessageAsync(msg.ChatMessageUuid, lastframe);
        var red = settings[BuiltIn.Keys.KiwiFarmsRedColor].Value;
        var green = settings[BuiltIn.Keys.KiwiFarmsGreenColor].Value;
        var net = wager * (decimal)payoutMulti - wager;
        var newBalance = await Money.NewWagerAsync(gambler.Id, wager, net, WagerGame.Keno2, ct: ctx);
        string outcome;
        if (payoutMulti == 0)
            outcome = $"[color={red}]lost {await wager.FormatKasinoCurrencyAsync()}[/color]";
        else if (net < 0) // some tables have payouts below 1x
            outcome = $"[color={red}]lost {await Math.Abs(net).FormatKasinoCurrencyAsync()} with a {payoutMulti}x multi[/color]";
        else
            outcome = $"[color={green}]won {await net.FormatKasinoCurrencyAsync()} with a {payoutMulti}x multi![/color]";

        await botInstance.SendChatMessageAsync(
            $"{user.FormatUsername()}, you {outcome}. Your balance is now: {await newBalance.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: cleanupDelay);
        botInstance.ScheduleMessageAutoDelete(msg, cleanupDelay);

        if (botInstance.BotServices.KasinoShop != null)
        {
            await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
            await botInstance.BotServices.KasinoShop.ProcessWagerTracking(gambler, WagerGame.Keno2, wager, net, newBalance);
        }
    }

    private string GetKenoBoard((List<int> playerPicks, List<int> casinoPicks) picks, int frameCounter)
    {
        int counter = 0;
        string board = "";
        for (int row = 0; row < Rows; row++)
        {
            for (int col = 0; col < Cols; col++)
            {
                counter++;
                bool playerNumber = picks.playerPicks.Contains(counter);
                bool activeCasinoNumber = picks.casinoPicks.Slice(0,frameCounter).Contains(counter);
                bool match = playerNumber && activeCasinoNumber;

                if (match) board += MatchRevealDisplay;
                else if (activeCasinoNumber) board += CasinoNumberDisplay;
                else if (playerNumber) board += PlayerNumberDisplay;
                else board += BlankSpaceDisplay;
            }

            board += "[br]";
        }
        return board;
    }
    
    private static (List<int> Player, List<int> Casino) BuildBoard(int picks, int matchCount, GamblerDbModel gambler)
    {
        var board = Shuffle(Enumerable.Range(1, KenoPayouts.BoardSize), gambler);
        var player = board.Take(picks).ToList();
        var misses = board.Skip(picks).Take(KenoPayouts.DrawSize - matchCount);
        // Shuffled again so that the matches aren't all revealed first
        var casino = Shuffle(player.Take(matchCount).Concat(misses), gambler);
        return (player, casino);
    }

    private static List<int> Shuffle(IEnumerable<int> source, GamblerDbModel gambler)
    {
        var list = source.ToList();
        for (var i = list.Count; i > 1; i--)
        {
            var j = Money.GetRandomNumber(gambler, 1, i);
            (list[i - 1], list[j - 1]) = (list[j - 1], list[i - 1]);
        }

        return list;
    }
    /// <summary>
    /// Several match counts can share a payout (usually 0x), so choose between them using their natural odds.
    /// </summary>
    private static int PickMatchCount(double payoutMulti, double[] payouts, double[] odds, GamblerDbModel gambler)
    {
        // Exact comparison is safe, Cecil returns the value straight out of this array
        var candidates = Enumerable.Range(0, payouts.Length).Where(i => payouts[i] == payoutMulti).ToList();
        var roll = Money.GetRandomDouble(gambler) * candidates.Sum(i => odds[i]);
        foreach (var candidate in candidates)
        {
            roll -= odds[candidate];
            if (roll < 0) return candidate;
        }

        return candidates[^1];
    }
}
