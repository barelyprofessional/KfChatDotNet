using System.Text.RegularExpressions;
using Humanizer;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Services;
using KfChatDotNetBot.Settings;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Commands.Kasino;

[KasinoCommand]
public class TempExcludeCommand : ICommand
{
    public List<Regex> Patterns => [
        new Regex("^admin kasino exclude$", RegexOptions.IgnoreCase),
        new Regex(@"^admin kasino exclude (?<user_id>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^admin kasino exclude (?<user_id>\d+) (?<seconds>\d+)$", RegexOptions.IgnoreCase),
    ];
    public string? HelpText => "Exclude somebody";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(10);
    public RateLimitOptionsModel? RateLimitOptions => null;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        await using var db = new ApplicationDbContext();
        if (!arguments.TryGetValue("user_id", out var userId))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, not enough arguments. !admin kasino exclude user_id seconds");
            return;
        }

        if (!userId.Value.TryParseInt(out var targetKfId))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid user ID.");
            return;
        }

        var targetUser = await db.Users.FirstOrDefaultAsync(x => x.KfId == targetKfId, cancellationToken: ctx);
        if (targetUser == null)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, couldn't find user with that ID");
            return;
        }

        var exclusionTime = TimeSpan.FromSeconds(600);
        if (arguments.TryGetValue("seconds", out var seconds))
        {
            if (!seconds.Value.TryParseInt(out var exclusionSeconds) || exclusionSeconds <= 0)
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, exclusion duration must be a positive number of seconds.");
                return;
            }
            exclusionTime = TimeSpan.FromSeconds(exclusionSeconds);
        }
        
        var targetGambler = await Money.GetGamblerEntityAsync(targetUser.Id, ct: ctx);

        if (targetGambler == null)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, {targetUser.KfUsername} can't be excluded as he's banned.");
            return;
        }
        targetGambler = await db.Gamblers.FirstOrDefaultAsync(x => x.Id == targetGambler.Id, cancellationToken: ctx);

        var activeExclusion = await Money.GetActiveExclusionAsync(targetGambler!.Id, ctx);
        if (activeExclusion != null)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, {targetUser.KfUsername} is already excluded until {activeExclusion.Expires}");
            return;
        }

        await db.Exclusions.AddAsync(new GamblerExclusionDbModel
        {
            Gambler = targetGambler,
            Expires = DateTimeOffset.UtcNow.Add(exclusionTime),
            Created = DateTimeOffset.UtcNow,
            Source = ExclusionSource.Administrative
        }, ctx);
        await db.SaveChangesAsync(ctx);
        await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, excluded {targetUser.KfUsername} for {exclusionTime.Humanize()}");
    }
}

[KasinoCommand]
public class KasinoGameToggleCommand : ICommand
{
    internal static readonly Regex GameSettingPattern = new(@"^Kasino\.(?<game>\w+)\.Enabled$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public List<Regex> Patterns => [
        new Regex(@"^admin kasino (?<game>\w+) (?<action>enable|disable)$", RegexOptions.IgnoreCase),
        new Regex("^kasino (?<action>open|close)$", RegexOptions.IgnoreCase)
    ];
    
    public string? HelpText => "Enable or disable a Kasino game (use 'all' to toggle all games)";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(10);
    public RateLimitOptionsModel? RateLimitOptions => null;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        if (!arguments.TryGetValue("action", out var actionArg))
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, usage: !admin kasino <game|all> enable|disable");
            return;
        }

        string gameName;

        if (!arguments.TryGetValue("game", out var gameArg))
        {
            gameName = "all";
        }
        else
        {
            gameName = gameArg.Value;
        }
        
        var action = actionArg.Value.ToLowerInvariant();
        var shouldEnable = action is "enable" or "open";
        var status = shouldEnable ? "enabled" : "disabled";
        
        await using var db = new ApplicationDbContext();

        var allGameSettings = await db.Settings
            .Where(s => s.Key.StartsWith("Kasino.") &&
                        s.Key.EndsWith(".Enabled") &&
                        s.Key != BuiltIn.Keys.KasinoShopEnabled &&
                        !s.Key.Contains("DailyDollar"))
            .ToListAsync(ctx);
        
        // Handle "all" games
        if (gameName.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var setting in allGameSettings)
            {
                await SettingsProvider.SetValueAsBooleanAsync(setting.Key, shouldEnable);
            }
            
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, all {allGameSettings.Count} Kasino games have been {status}.");
            return;
        }
        
        // Handle individual game - find matching setting key
        var matchedSetting = allGameSettings.FirstOrDefault(s =>
        {
            var match = GameSettingPattern.Match(s.Key);
            return match.Success && match.Groups["game"].Value.Equals(gameName, StringComparison.OrdinalIgnoreCase);
        });
        
        if (matchedSetting is null)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, unknown game '{gameName}'. Use '!admin kasino games' to see available games, or use 'all' to toggle all games.");
            return;
        }
        
        await SettingsProvider.SetValueAsBooleanAsync(matchedSetting.Key, shouldEnable);
        
        var match = GameSettingPattern.Match(matchedSetting.Key);
        var gameDisplayName = match.Groups["game"].Value.Humanize();
        
        await botInstance.SendChatMessageAsync(
            $"{user.FormatUsername()}, {gameDisplayName} has been {status}.");
    }
}

[KasinoCommand]
public class KasinoGameListCommand : ICommand
{
    public List<Regex> Patterns => [
        new Regex(@"^admin kasino games$", RegexOptions.IgnoreCase)
    ];
    
    public string? HelpText => "List all kasino games and their status";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(10);
    public RateLimitOptionsModel? RateLimitOptions => null;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var response = $"{user.FormatUsername()}, Kasino games:[br]";
        var colors = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KiwiFarmsGreenColor, 
            BuiltIn.Keys.KiwiFarmsRedColor
        ]);

        await using var db = new ApplicationDbContext();

        var allGameSettings = await db.Settings
            .Where(s => s.Key.StartsWith("Kasino.") &&
                        s.Key.EndsWith(".Enabled") &&
                        s.Key != BuiltIn.Keys.KasinoShopEnabled)
            .ToListAsync(ctx);

        var orderedSettings = allGameSettings.OrderBy(s =>
        {
            var match = KasinoGameToggleCommand.GameSettingPattern.Match(s.Key);
            return match.Groups["game"].Value;
        });

        foreach (var setting in orderedSettings)
        {
            var isEnabled = setting.Value?.Equals("true", StringComparison.OrdinalIgnoreCase) ?? false;
            var match = KasinoGameToggleCommand.GameSettingPattern.Match(setting.Key);
            var gameName = match.Groups["game"].Value.Humanize();

            var status = isEnabled
                ? $"[B][COLOR={colors[BuiltIn.Keys.KiwiFarmsGreenColor].Value}]ENABLED[/COLOR][/B]"
                : $"[B][COLOR={colors[BuiltIn.Keys.KiwiFarmsRedColor].Value}]DISABLED[/COLOR][/B]";

            response += $"{gameName}: {status}[br]";
        }

        await botInstance.SendChatMessageAsync(response);
    }
}