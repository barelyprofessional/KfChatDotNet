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
public class DiceCommand : ICommand
{
    public List<Regex> Patterns => [
        new Regex(@"dice (?<amount>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^dice (?<amount>\d+\.\d+)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!dice, roll the dice (not really, you roll between 0 - 100)";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(5);
    public RateLimitOptionsModel? RateLimitOptions => new()
    {
        MaxInvocations = 3,
        Window = TimeSpan.FromSeconds(15)
    };

    private double HouseEdge = 0.98;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoGameDisabledMessageCleanupDelay, BuiltIn.Keys.KasinoDiceCleanupDelay,
            BuiltIn.Keys.KasinoDiceEnabled
        ]);
        
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }

        // Check if dice is enabled
        var diceEnabled = (settings[BuiltIn.Keys.KasinoDiceEnabled]).ToBoolean();
        if (!diceEnabled)
        {
            var gameDisabledCleanupDelay= TimeSpan.FromMilliseconds(settings[BuiltIn.Keys.KasinoGameDisabledMessageCleanupDelay].ToType<int>());
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, dice is currently disabled.", autoDeleteAfter: gameDisabledCleanupDelay);
            return;
        }
        
        var cleanupDelay = TimeSpan.FromMilliseconds(settings[BuiltIn.Keys.KasinoDiceCleanupDelay].ToType<int>());
        
        if (!arguments.TryGetValue("amount", out var amount))
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, not enough arguments. !dice <wager>", autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        var wager = Convert.ToDecimal(amount.Value, CultureInfo.InvariantCulture);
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
        
        if (wager == 0)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you have to wager more than {await wager.FormatKasinoCurrencyAsync()}",
                autoDeleteAfter: cleanupDelay);
            RateLimitService.RemoveMostRecentEntry(user, this);
            return;
        }
        //Kasino Shop
        if (botInstance.BotServices.KasinoShop != null)
        {
            await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
            HouseEdge += (double)botInstance.BotServices.KasinoShop.Gambler_Profiles[user.KfId].GetHouseEdgeModifier(wager);
        }
        var rolled = Money.GetRandomDouble(gambler);
        var colors =
            await SettingsProvider.GetMultipleValuesAsync([
                BuiltIn.Keys.KiwiFarmsGreenColor, BuiltIn.Keys.KiwiFarmsRedColor
            ]);
        // print dice game slider
        if (rolled < .5 && rolled > 1 - HouseEdge / 2)
        {
            //you already would have won, but the number is below 50, so add 50 to make it higher. this is only applicable on rigged rolls
            rolled += .5;
        }
        await botInstance.SendChatMessageAsync($"{ConstructDiceGameOutput(rolled, HouseEdge)}", autoDeleteAfter: cleanupDelay);
        decimal newBalance;
        if (rolled > 1 - HouseEdge / 2)
        {
            // you win dice
            newBalance = await Money.NewWagerAsync(gambler.Id, wager, wager, WagerGame.Dice, ct: ctx);
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you rolled a {rolled * 100:N2} and [B][COLOR={colors[BuiltIn.Keys.KiwiFarmsGreenColor].Value}]WON![/COLOR][/B] " +
                $"You won {await wager.FormatKasinoCurrencyAsync()} and your balance is now {await newBalance.FormatKasinoCurrencyAsync()}", autoDeleteAfter: cleanupDelay);
            //Kasino Shop stuff----------------------------------------------------------------------
            if (botInstance.BotServices.KasinoShop != null)
            {
                await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
                await botInstance.BotServices.KasinoShop.ProcessWagerTracking(gambler, WagerGame.Dice, wager, wager, newBalance);
            }
            //---------------------------------------------------------------------------------------
        }
        else
        {
            // you lose dice
            newBalance = await Money.NewWagerAsync(gambler.Id, wager, -wager, WagerGame.Dice, ct: ctx);
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you rolled a {rolled * 100:N2} and [B][COLOR={colors[BuiltIn.Keys.KiwiFarmsRedColor].Value}]LOST![/COLOR][/B] " +
                $"Your balance is now {await newBalance.FormatKasinoCurrencyAsync()}", autoDeleteAfter: cleanupDelay);
            //Kasino Shop stuff----------------------------------------------------------------------
            if (botInstance.BotServices.KasinoShop != null)
            {
                await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
                await botInstance.BotServices.KasinoShop.ProcessWagerTracking(gambler, WagerGame.Dice, wager, -wager, newBalance);
            }
            //---------------------------------------------------------------------------------------
        }
    }

    private static string ConstructDiceGameOutput(double rolled, double edge)
    {
        // returns two rows as one string
        // row one has dice emoji shifted using spaces by appropriate amount according to rolled
        // second row constructs the dice "meter" according to game specs
        const string diceEmoji = "\U0001f3b2";
        const string invisibleAsciiSpace = "\u2800";  //U+2800
        // 21 ASCII spaces fills the display, 20 dashes and one | fills the meter
        // rolled * 21 * invisible ascii space creates the illusion of dice being aligned with rolled number
        var toShift = (int)Math.Round(21 * rolled);
        var diceDisplayShifted = string.Concat(Enumerable.Repeat(invisibleAsciiSpace, toShift));
        diceDisplayShifted += diceEmoji;

        const int DICE_METER_LENGTH = 20; // uhh this should influence how much the dice emoji is shifted as declared before just leave at 20 for now
        const string DICE_METER_LEFT = "─";
        const string DICE_METER_LEFT_COLOR = "#f1323e"; // red for lose
        const string DICE_METER_MIDDLE = "┃";
        const string DICE_METER_MIDDLE_COLOR = "#886cff"; // I forgot what this color is
        const string DICE_METER_RIGHT = "─";
        const string DICE_METER_RIGHT_COLOR = "#3dd179"; // green for win

        var diceMeter = "";

        if (rolled > 0.5 && rolled <= 1 - edge / 2)
        {
            // rigged dice scenario
            diceMeter += $"[B][COLOR={DICE_METER_LEFT_COLOR}]";
            var redMeterLength = Math.Min((int)Math.Round(DICE_METER_LENGTH * rolled + 1), DICE_METER_LENGTH);
            diceMeter += string.Concat(Enumerable.Repeat(DICE_METER_LEFT, redMeterLength));
            diceMeter += $"[/COLOR][COLOR={DICE_METER_MIDDLE_COLOR}]{DICE_METER_MIDDLE}[/COLOR][COLOR={DICE_METER_RIGHT_COLOR}]";
            diceMeter += string.Concat(Enumerable.Repeat(DICE_METER_RIGHT, DICE_METER_LENGTH - (diceMeter.Split(DICE_METER_LEFT).Length - 1))) + "[/COLOR][/B]  [img]https://i.ddos.lgbt/u/Nq3JXD.webp[/img]";
        }
        else
        {
            // no rig scenario
            diceMeter += $"[B][COLOR={DICE_METER_LEFT_COLOR}]";
            diceMeter += string.Concat(Enumerable.Repeat(DICE_METER_LEFT, DICE_METER_LENGTH / 2)); // ---------
            diceMeter += "[/COLOR]";
            diceMeter += $"[COLOR={DICE_METER_MIDDLE_COLOR}]{DICE_METER_MIDDLE}[/COLOR]"; // |
            diceMeter += $"[COLOR={DICE_METER_RIGHT_COLOR}]";
            diceMeter += string.Concat(Enumerable.Repeat(DICE_METER_RIGHT, DICE_METER_LENGTH / 2)); // --------
            diceMeter += "[/COLOR][/B]";
            
        }
        return $"{diceDisplayShifted}\n{diceMeter}";
    }
}
