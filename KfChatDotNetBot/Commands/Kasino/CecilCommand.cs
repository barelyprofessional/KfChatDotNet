using System.Globalization;
using System.Text.RegularExpressions;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Services;
using KfChatDotNetBot.Settings;

namespace KfChatDotNetBot.Commands.Kasino;

[KasinoCommand]
[WagerCommand]
public class CecilCommand : ICommand
{
    public List<Regex> Patterns => [
        new Regex(@"^cecil (?<bet>\d+(?:\.\d+)?) (?<difficulty>\d+(?:\.\d+)?) (?<maxwin>\d+(?:\.\d+)?)", RegexOptions.IgnoreCase),
        new Regex(@"^cecil (?<bet>\d+(?:\.\d+)?) (?<difficulty>\d+(?:\.\d+)?)", RegexOptions.IgnoreCase),
        new Regex(@"^cecil (?<bet>\d+(?:\.\d+)?)", RegexOptions.IgnoreCase),
        new Regex("^cecil")
    ];
    
    public string? HelpText => "!cecil <bet> <optional difficulty> <optional max win>";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(60);
    public RateLimitOptionsModel? RateLimitOptions => new()
    {
        MaxInvocations = 5,
        Window = TimeSpan.FromSeconds(10)
    };

    public const double MIN_DIFFICULTY = 0.01;
    public double MAX_DIFFICULTY = 10;
    public const double MAX_MAXWIN = 10000;
    public decimal HOUSE_EDGE = 0.98m;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments,
        CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }

        var cleanupDelay = TimeSpan.FromSeconds(15);
        var settings = await SettingsProvider.GetMultipleValuesAsync([BuiltIn.Keys.KasinoCecilEnabled]);
        
        var cecilEnabled = settings[BuiltIn.Keys.KasinoCecilEnabled].ToBoolean();
        if (!cecilEnabled)
        {
            await botInstance.ReplyToUser(message, 
                $"{user.FormatUsername()}, Cecil is currently disabled.", autoDeleteAfter: cleanupDelay);
            return;
        }
        
        if (!arguments.TryGetValue("bet", out var amount)) //if user just enters !keno
        {
            await botInstance.ReplyToUser(message,
                $"{user.FormatUsername()}, not enough arguments. !cecil <bet> <optional difficulty> <[i]optional max win > 1[/i]> - Cecil Tool: https://bossmanjack.net/cecil.html", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }

        var wager = Convert.ToDecimal(amount.Value, CultureInfo.InvariantCulture);
        if (wager <= 0)
        {
            await botInstance.ReplyToUser(message,
                $"{user.FormatUsername()}, your wager must be greater than zero.", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        if (gambler.Balance < wager)
        {
            await botInstance.ReplyToUser(message,
                $"{user.FormatUsername()}, your balance of {await gambler.Balance.FormatKasinoCurrencyAsync()} isn't enough for this wager.", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }


        bool shopActive = botInstance.BotServices.KasinoShop != null;
        if (shopActive)
        {
            await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
            HOUSE_EDGE += botInstance.BotServices.KasinoShop!.Gambler_Profiles[user.KfId].GetHouseEdgeModifier(wager);
        }

        HOUSE_EDGE = Math.Max(HOUSE_EDGE, 0.001m);
        var difficulty = 1.0;
        bool customDiff = false;
        double result;
        if (arguments.TryGetValue("difficulty", out var diff))
        {
            difficulty = Convert.ToDouble(diff.Value, CultureInfo.InvariantCulture);
            customDiff = true;
            if (difficulty < MIN_DIFFICULTY || difficulty > MAX_DIFFICULTY)
            {
                await botInstance.ReplyToUser(message,
                    $"{user.FormatUsername()}, difficulty setting must be between {MIN_DIFFICULTY} and {MAX_DIFFICULTY}.", autoDeleteAfter: cleanupDelay);
                RateLimitService.RemoveMostRecentEntry(user, this);
                return;
            }
        }

        if (!customDiff && shopActive &&
            botInstance.BotServices.KasinoShop!.Gambler_Profiles[user.KfId].Difficulty != "")
        {
            var skew = Skew.FromToken(botInstance.BotServices.KasinoShop!.Gambler_Profiles[user.KfId].Difficulty);
            result = Cecil.Consult(RigToRtp(skew, (double)HOUSE_EDGE));
        }
        else if (!arguments.TryGetValue("maxwin", out var maxWin))
        {
            var skew = new GammaSkew(difficulty, 0);
            skew.Rig((double)HOUSE_EDGE, 0);
            result = Cecil.Consult(skew, 0);
        }
        else
        {
            var mWin = Convert.ToDouble(maxWin.Value, CultureInfo.InvariantCulture);
            if (mWin <= 1 || mWin > MAX_MAXWIN)
            {
                await botInstance.ReplyToUser(message, $"{user.FormatUsername()}, max win must be greater than 1 and at most {MAX_MAXWIN}.", autoDeleteAfter: cleanupDelay);
                RateLimitService.RemoveMostRecentEntry(user, this);
                return;
            }
            var skew = new BetaSkew(difficulty, mWin, 0);
            result = Cecil.Consult(RigToRtp(skew, (double)HOUSE_EDGE));
        }
        

        var payout = wager * Convert.ToDecimal(result);
        var net = payout - wager;
        var newBalance = await Money.NewWagerAsync(gambler.Id, wager, net, WagerGame.Cecil, ct: ctx);
        //Kasino Shop stuff----------------------------------------------------------------------
        if (botInstance.BotServices.KasinoShop != null)
        {
            await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
            await botInstance.BotServices.KasinoShop.ProcessWagerTracking(gambler, WagerGame.Cecil, wager, net, newBalance);
        }
        //---------------------------------------------------------------------------------------
        var colors =
            await SettingsProvider.GetMultipleValuesAsync([
                BuiltIn.Keys.KiwiFarmsGreenColor, BuiltIn.Keys.KiwiFarmsRedColor
            ]);
        var red = colors[BuiltIn.Keys.KiwiFarmsRedColor].Value;
        var green = colors[BuiltIn.Keys.KiwiFarmsGreenColor].Value;
        var color = (payout > wager) ? green : red;
        await botInstance.ReplyToUser(message, 
            $"{user.FormatUsername()}, Cecil has determined you are due [color={color}]{await payout.FormatKasinoCurrencyAsync()}[/color] from your wager of {await wager.FormatKasinoCurrencyAsync()}. Balance: {await newBalance.FormatKasinoCurrencyAsync()}", autoDeleteAfter: cleanupDelay);

    }

    private static Skew RigToRtp(Skew skew, double rtp)
    {
        const double normalRtp = 0.98;
        if (skew is BetaSkew b && rtp > normalRtp)
        {
            skew = new BetaSkew(b.Weight, b.MaxWin * rtp / normalRtp, 0);
        }

        skew.LossRate = 0;
        skew.Rig(rtp, 0);
        return skew;
    }
}
