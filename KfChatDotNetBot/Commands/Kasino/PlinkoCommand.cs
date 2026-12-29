using System.Globalization;
using System.Text.RegularExpressions;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Services;
using KfChatDotNetBot.Settings;
using NLog;
using RandN;
using RandN.Compat;

namespace KfChatDotNetBot.Commands.Kasino;

[KasinoCommand]
[WagerCommand]
public class PlinkoCommand : ICommand
{
    public List<Regex> Patterns => [
        new Regex(@"^plinko (?<amount>\d+(?:\.\d+)?) (?<number>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^plinko (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex("^plinko")
    ];
    public string? HelpText => "!plinko <bet amount> <optional number of balls 1 - 10, default 1 if nothing entered>";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(10)
    };

    private const string NULLSPACE =   "⚫";
    private const string EMPTYSPACE =  "⚪";
    private const string BALL =        "🟠";
    private const string LOSESPACE =   "🔻";
    private const string SMALLWINSPACE = "🟢";
    private const string MIDWINSPACE = "🍀";
    private const string BIGWINSPACE = "💲";
    
    private const int DIFFICULTY = 8;//maybe plan to allow user to change difficulty of plinko in future updates, would need to change the payout logic though
    private const double BaseVacuum = 0.25;
    private decimal HOUSE_EDGE = (decimal)0.98;
    
    private static Dictionary<decimal, string> PAYOUTSTOSTRING = new Dictionary<decimal, string>()
    {
        {69, BIGWINSPACE},
        {(decimal)42.069, MIDWINSPACE},
        {9, SMALLWINSPACE},
        {(decimal)0.1, LOSESPACE}
    };
    
    private static readonly Dictionary<int, decimal> PlinkoPayoutBoard = new()
    {
        {0, 69},
        {2, (decimal)42.069},
        {4, 9},
        {6, (decimal)0.1},
        {8, (decimal)0.1},
        {10, 9},
        {12, (decimal)42.069},
        {14, 69}
        
    };

    private static readonly List<(int row, int col)> validPositions;
    
    private static readonly Dictionary<int, List<int>> validColumnsForRow;

    static PlinkoCommand()
    {
        validPositions = [(0, DIFFICULTY - 1)];
        validColumnsForRow = new Dictionary<int, List<int>>();

        for (int i = 1; i < DIFFICULTY; i++)
        {
            var previousRowPositions = validPositions.Where(p => p.row == i - 1).ToList();
            foreach (var pos in previousRowPositions)
            {
                var leftChild = (i, pos.col - 1);
                var rightChild = (i, pos.col + 1);
                if (!validPositions.Contains(leftChild)) validPositions.Add(leftChild);
                if (!validPositions.Contains(rightChild)) validPositions.Add(rightChild);
            }
        }

        foreach (var position in validPositions)
        {
            if (!validColumnsForRow.ContainsKey(position.row)) validColumnsForRow.Add(position.row, [position.col]);
            else validColumnsForRow[position.row].Add(position.col);
        }
    }
    
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        
        
        
        decimal payout = 0;
        decimal currentPayout = 0;
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoPlinkoCleanupDelay, BuiltIn.Keys.KiwiFarmsGreenColor, BuiltIn.Keys.KiwiFarmsRedColor,
            BuiltIn.Keys.KasinoPlinkoEnabled, BuiltIn.Keys.KasinoGameDisabledMessageCleanupDelay
        ]);

        if (!settings[BuiltIn.Keys.KasinoPlinkoEnabled].ToBoolean())
        {
            var gameDisabledCleanupDelay= TimeSpan.FromMilliseconds(settings[BuiltIn.Keys.KasinoGameDisabledMessageCleanupDelay].ToType<int>());
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, plinko is currently disabled.", autoDeleteAfter: gameDisabledCleanupDelay);
            return;
        }
        var cleanupDelay = TimeSpan.FromMilliseconds(settings[BuiltIn.Keys.KasinoPlinkoCleanupDelay].ToType<int>());
        if (!arguments.TryGetValue("amount", out var amount))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, not enough arguments. !plinko <wager> <optional number of balls default 1>", autoDeleteAfter: cleanupDelay);
            return;
        }
        var wager = Convert.ToDecimal(amount.Value, CultureInfo.InvariantCulture);
        /*if (wager > 1)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, plinko is currently limited to 1 KKK wagers while bugs are ironed out.",
                autoDeleteAfter: TimeSpan.FromSeconds(15));
            return;
        }*/
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        
        
        int numberOfBalls = 0;
        if (!arguments.TryGetValue("number", out var number))
        {
            numberOfBalls = 1;
        }
        else numberOfBalls = Convert.ToInt32(number.Value);

        if (numberOfBalls < 1 || numberOfBalls > 10)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you can only play with 1 - 10 balls at a time", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        if (gambler.Balance < wager * numberOfBalls)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, your balance of {await gambler.Balance.FormatKasinoCurrencyAsync()} isn't enough for this wager.", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        
        if (wager <= 0)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you have to wager more than {await wager.FormatKasinoCurrencyAsync()}",
                autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        //KasinoShop stuff -------------------------------------------------------------------------
        if (botInstance.BotServices.KasinoShop != null)
        {
            await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
            HOUSE_EDGE += botInstance.BotServices.KasinoShop.Gambler_Profiles[user.KfId].GetHouseEdgeModifier(wager * numberOfBalls);
        }
        //------------------------------------------------------------------------------------------
        var vacuum = PullFor((double)HOUSE_EDGE);
        List<PlinkoBall> ballsNotInPlay = new List<PlinkoBall>();
        List<PlinkoBall> ballsInPlay = new List<PlinkoBall>();
        for (int i = 0; i < numberOfBalls; i++)
        {
            ballsNotInPlay.Add(new PlinkoBall(vacuum));
        }
        //game starts here
        var size = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoPlinkoSize)).ToType<int>();
        int breakCounter = 0;
        var plinkoMessageID = await botInstance.SendChatMessageAsync($"[size={size}]" + PlinkoBoardDisplay(ballsInPlay), autoDeleteAfter: cleanupDelay);
        while (plinkoMessageID.ChatMessageUuid == null && breakCounter < 1000) { 
            await Task.Delay(100, ctx);
            breakCounter++;
        }
        if (breakCounter >= 999){
            throw new Exception("game broke while waiting for chat message id");
        }
        breakCounter = 0;
        var logger = LogManager.GetCurrentClassLogger();
        string lastPayoutMessage = "";
        string PlinkoMessage = "";
        while (ballsNotInPlay.Count > 0 || ballsInPlay.Count > 0)
        {
            breakCounter++;
            if (breakCounter >= numberOfBalls * 10) throw new Exception("stuck in while loop in plinko");
            currentPayout = 0;
            if (ballsNotInPlay.Count > 0)
            {
                ballsInPlay.Add(ballsNotInPlay[0]);
                ballsNotInPlay.RemoveAt(0);
            }
            PlinkoMessage = $"[size={size}]" + PlinkoBoardDisplay(ballsInPlay) + "[/size][br]" + lastPayoutMessage;
            await botInstance.KfClient.EditMessageAsync(plinkoMessageID.ChatMessageUuid!, PlinkoMessage, ct: ctx);
            if (ballsInPlay[0].POSITION.row == DIFFICULTY - 1) //once your ball has reached the bottom calculate the payout
            {
                currentPayout = wager * PlinkoPayoutBoard[ballsInPlay[0].POSITION.col];
                payout += currentPayout;
                if (currentPayout == wager * 25) logger.Info($"Plinko: Max win on plinko, ball position: ({ballsInPlay[0].POSITION.row}, {ballsInPlay[0].POSITION.col})");
                if (currentPayout > wager)
                {
                    lastPayoutMessage = ($"{user.FormatUsername()}, you [color={settings[BuiltIn.Keys.KiwiFarmsGreenColor].Value!}]won[/color] {await currentPayout.FormatKasinoCurrencyAsync()} from a plinko ball worth {await wager.FormatKasinoCurrencyAsync()}!");
                }
                else
                {
                    var lossDisplay = wager - currentPayout;
                    lastPayoutMessage = ($"{user.FormatUsername()}, you [color={settings[BuiltIn.Keys.KiwiFarmsRedColor].Value!}]lost[/color] {await lossDisplay.FormatKasinoCurrencyAsync()} from a plinko ball worth {await wager.FormatKasinoCurrencyAsync()}.");
                }
                ballsInPlay.RemoveAt(0);
            }
            foreach (var ball in ballsInPlay)
            {
                ball.Iterate();
            }

            await Task.Delay(300, ctx);
            PlinkoMessage = $"[size={size}]"+PlinkoBoardDisplay(ballsInPlay) + "[/size][br]" + lastPayoutMessage;
            await botInstance.KfClient.EditMessageAsync(plinkoMessageID.ChatMessageUuid!, PlinkoMessage, ct: ctx);
            await Task.Delay(300, ctx);

        }
        var newBalance = await Money.NewWagerAsync(gambler.Id, wager*numberOfBalls, payout-(wager*numberOfBalls), WagerGame.Plinko, ct: ctx);
        await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, [u]you won {await payout.FormatKasinoCurrencyAsync()} from {numberOfBalls} plinko balls worth ${wager} KKK. Balance: {await newBalance.FormatKasinoCurrencyAsync()}", autoDeleteAfter: cleanupDelay);
        //Kasino Shop stuff----------------------------------------------------------------------
        if (botInstance.BotServices.KasinoShop != null)
        {
            await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
            await botInstance.BotServices.KasinoShop.ProcessWagerTracking(gambler, WagerGame.Plinko, wager*numberOfBalls, payout-(wager*numberOfBalls), newBalance);
        }
        //---------------------------------------------------------------------------------------
    }

    public string PlinkoBoardDisplay(List<PlinkoBall> balls)
    {
        string board = "";
        bool spaceIsBall = false;
        bool spaceIsValid = false;
        
        for (int row = 0; row < DIFFICULTY; row++)
        {
            for (int col = 0; col < DIFFICULTY*2-1; col++)
            {
                spaceIsBall = false;
                spaceIsValid = false;
                foreach (var position in validPositions)
                {
                    if (position.row == row && position.col == col)
                    {
                        spaceIsValid = true;
                        foreach (var ball in balls)
                        {
                            if (ball.POSITION.row == row && ball.POSITION.col == col)
                            {
                                board += BALL;
                                spaceIsBall = true;
                                break;
                            }
                        }

                        if (!spaceIsBall)
                        {
                            if (row == DIFFICULTY - 1)
                            {
                                foreach (var num in new List<int>(){0,2,4,6,8,10,12,14}) 
                                    if (col == num) board += PAYOUTSTOSTRING[PlinkoPayoutBoard[num]];
                            }
                            else board += EMPTYSPACE;
                        }
                    }
                }

                if (!spaceIsValid) board += NULLSPACE;

            }

            board += "[br]";
        }

        return board.GridToTable();
    }
    public class PlinkoBall
    {
        private RandomShim<StandardRng> RAND = RandomShim.Create(StandardRng.Create());
        private readonly double _vacuum;
        public (int row, int col) POSITION;
        public PlinkoBall(double vacuum)
        {
            _vacuum = vacuum;
            POSITION = validPositions[0];
            
        }
        public void Iterate()
        {
            double rng = RAND.NextDouble();
            bool evenrow = POSITION.row % 2 == 0;
            if (POSITION.col < DIFFICULTY-1)
            {
                rng -= _vacuum;
            }
            else if (POSITION.col > DIFFICULTY-1)
            {
                rng += _vacuum;
            }
            switch (rng)
            {
                case >= 0.5:
                    POSITION.col--;
                    break;
                    
                case < 0.5:
                    POSITION.col++;
                    break;
                default:
                    throw new Exception("generated an incorrect number");
            }

            POSITION.row++;
        }
    }
    //claude--
    private static double PlinkoRtp(double pull)
    {
        var chance = new double[17];
        chance[8] = 1;
        for (int row = 0; row < 7; row++)
        {
            var next = new double[17];
            for (int c = 1; c < 16; c++)
            {
                double right = c < 8 ? 0.5 + pull : c > 8 ? 0.5 - pull : 0.5;
                next[c + 1] += chance[c] * right;
                next[c - 1] += chance[c] * (1 - right);
            }
            chance = next;
        }
        return 69 * (chance[1] + chance[15]) + 42.069 * (chance[3] + chance[13])
                                             + 9 * (chance[5] + chance[11]) + 0.1 * (chance[7] + chance[9]);
    }
    private static double PullFor(double rtp)
    {
        double lo = 0, hi = 0.5;
        for (int i = 0; i < 40; i++)
        {
            var mid = (lo + hi) / 2;
            if (PlinkoRtp(mid) > rtp) lo = mid; else hi = mid;
        }
        return lo;
    }
}
