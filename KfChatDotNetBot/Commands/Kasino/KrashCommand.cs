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
public class KrashBetCommand : ICommand
{
    public List<Regex> Patterns => [
        new Regex(@"^krash (?<amount>\d+(?:\.\d+)?) (?<multi>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^krash (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^krash", RegexOptions.IgnoreCase)
    ];
    
    public string? HelpText => "!krash <amount> [multi] to start or join a krash, optionally cashing out by itself at that multi. !krash to cash out";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(90);
    public RateLimitOptionsModel? RateLimitOptions => null;
    public SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.Public;
    
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments,
        CancellationToken ctx)
    {
        var settings =
            await SettingsProvider.GetMultipleValuesAsync([
                BuiltIn.Keys.KasinoKrashEnabled, BuiltIn.Keys.KasinoKrashCleanupDelay,
                BuiltIn.Keys.KasinoGameDisabledMessageCleanupDelay
            ]);
        var cleanupDelay = TimeSpan.FromMilliseconds(settings[BuiltIn.Keys.KasinoKrashCleanupDelay].ToType<int>());
        
        var krashEnabled = settings[BuiltIn.Keys.KasinoKrashEnabled].ToBoolean();
        if (!krashEnabled)
        {
            var gameDisabledCleanupDelay =
                TimeSpan.FromMilliseconds(settings[BuiltIn.Keys.KasinoGameDisabledMessageCleanupDelay].ToType<int>());
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, krash is currently disabled.", autoDeleteAfter: gameDisabledCleanupDelay);
            return;
        }
        
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);

        if (gambler == null)
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        
        if (botInstance.BotServices.KasinoKrash == null)
        {
            await botInstance.SendChatMessageAsync("Krash is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        decimal multi;
        decimal wager;
        if (!arguments.TryGetValue("amount", out var amountGroup))
        {
            //attempt to cash out a currently running game
            await botInstance.BotServices.KasinoKrash.AttemptKrash(gambler);
            return;
        }
        if (!arguments.TryGetValue("multi", out var multiGroup))
        {
            multi = -1;
        }
        else
        {
            multi = Convert.ToDecimal(multiGroup.Value, CultureInfo.InvariantCulture);
        }
        wager = Convert.ToDecimal(amountGroup.Value, CultureInfo.InvariantCulture);
        if (wager <= 0)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, your wager must be greater than zero.", autoDeleteAfter: TimeSpan.FromSeconds(5));
            return;
        }
        if (multi != -1 && (multi < 1.01m || multi > 25000m))
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, your target multiplier must be between 1.01 and 25000.", autoDeleteAfter: TimeSpan.FromSeconds(5));
            return;
        }
        //decimal wagerLimit = 10;
        if (wager > gambler.Balance)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, your balance of {await gambler.Balance.FormatKasinoCurrencyAsync()} is not enough to bet {wager} on krash.", autoDeleteAfter: TimeSpan.FromSeconds(5));
            return;
        }

        /*if (wager > wagerLimit)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you can't bet more than {wagerLimit} on krash during testing.",
                autoDeleteAfter: TimeSpan.FromSeconds(5));
            return;
        }*/
        if (botInstance.BotServices.KasinoKrash.TheGame == null)
        {
            //start a new game
            await botInstance.BotServices.KasinoKrash.StartGame(gambler, wager, multi);
        }
        else
        {
            //add to the existing game
            await botInstance.BotServices.KasinoKrash.AddParticipant(gambler, wager, multi);
        }
    }
}
