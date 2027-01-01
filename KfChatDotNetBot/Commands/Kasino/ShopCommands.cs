using System.Globalization;
using System.Text.RegularExpressions;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Services;

namespace KfChatDotNetBot.Commands.Kasino;

[KasinoCommand]
public class ShopToggleCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^admin shop (?<action>enable|disable)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!admin shop <enable|disable> to enable or disable the Kasino Shop.";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(15);
    public RateLimitOptionsModel? RateLimitOptions => null;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var enable = arguments["action"].Value.Equals("enable", StringComparison.OrdinalIgnoreCase);
        string reply;
        if (enable)
        {
            var changed = await botInstance.BotServices.EnableKasinoShopAsync(ctx);
            if (changed)
            {
                reply = $"{user.FormatUsername()}, Kasino Shop has been enabled.";
            }
            else
            {
                reply = $"{user.FormatUsername()}, Kasino Shop is already enabled.";
            }
        }
        else
        {
            var changed = await botInstance.BotServices.DisableKasinoShopAsync(ctx);
            if (changed)
            {
                reply = $"{user.FormatUsername()}, Kasino Shop has been disabled.";
            }
            else
            {
                reply = $"{user.FormatUsername()}, Kasino Shop is already disabled.";
            }
        }

        await botInstance.SendChatMessageAsync(reply);
    }
}

[ShopCommand]
public class ShopGlobalResetCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^admin shop global reset$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!admin shop global reset to reset all Kasino Shop profiles.";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(120)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        await botInstance.BotServices.KasinoShop!.ResetAllProfilesAsync(ctx);
    }
}

[ShopCommand]
public class ShopGlobalLoanResetCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^admin shop global loan reset$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!admin shop global loan reset to clear all Kasino Shop loans.";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(120)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        await botInstance.BotServices.KasinoShop!.ResetAllLoansAsync(ctx);
    }
}

[ShopCommand]
public class ShopHelpCommand : ICommand
{
    private const string KasinoShopHelpLink = "https://bossmanjack.net/ShopHelp.html";

    public List<Regex> Patterns =>
    [
        new Regex(@"^shop help$", RegexOptions.IgnoreCase),
        new Regex(@"^help shop$", RegexOptions.IgnoreCase),
        new Regex(@"^shop$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop to get a link to the Kasino Shop help guide.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(120)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        await botInstance.BotServices.KasinoShop!.EnsureProfileAsync(gambler, ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.SendChatMessageAsync(
            $"{user.FormatUsername()} - Kasino Shop Help Tool: {KasinoShopHelpLink}",
            autoDeleteAfter: TimeSpan.FromSeconds(15));
    }
}

[ShopCommand]
public class ShopSetDifficultyCommand : ICommand
{
    private const string CecilHelperLink = "https://i.ddos.lgbt/raw/CecilHelper.html";

    public List<Regex> Patterns =>
    [
        new Regex(@"^shop difficulty\s*$", RegexOptions.IgnoreCase),
        new Regex(@"^shop difficulty (?<betstr>.+)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop difficulty <profile|default> to set or reset your difficulty for Cecil-based games using the Cecil tool.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(120)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("betstr", out var betstr))
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, use the cecil tool to set your difficulty. {CecilHelperLink}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var diff = betstr.Value.Trim();
        if (diff.Length == 0)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, use the cecil tool to set your difficulty. {CecilHelperLink}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (diff.Equals("DEFAULT", StringComparison.OrdinalIgnoreCase))
        {
            await shop.SetDifficultyAsync(gambler, "", ctx);
            await botInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, difficulty successfully reset.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var validationError = ValidateDifficultyProfile(diff);
        if (validationError != null)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, {validationError}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await shop.SetDifficultyAsync(gambler, diff, ctx);
        await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, difficulty successfully set.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    private static string? ValidateDifficultyProfile(string diff)
    {
        var parts = diff.Split(':');
        var typeId = parts[0].ToUpper(CultureInfo.InvariantCulture);

        if (typeId == "B")
        {
            if (parts.Length != 5)
                return $"Beta profile format error. Expected 5 parameters, but found {parts.Length}.";

            if (!parts[1].TryParseDouble(out var weight) || !double.IsFinite(weight) || weight <= 0)
                return $"volatility weight value '{parts[1]}' is not valid, value must be a number greater than 0.";

            if (!parts[2].TryParseDouble(out var maxWin) || !double.IsFinite(maxWin) || maxWin <= 1.0)
                return $"Max Win value '{parts[2]}' is not valid, value must be a number greater than 1.0x.";

            if (!parts[3].TryParseDouble(out var lossRate) || !double.IsFinite(lossRate) || lossRate < 0 || lossRate >= 1.0)
                return $"loss rate percentage '{parts[3]}' is not valid, value must be between 0.0 and 1.0.";

            if (!parts[4].TryParseDouble(out var targetEv) || !double.IsFinite(targetEv) || targetEv <= 0)
                return $"target EV calculation setup value '{parts[4]}' is not valid, value must be a number greater than 0.";

            if (maxWin > 10000)
                return "maximum max win is 10,000x for now.";

            if (targetEv > 1.0)
                return $"house protection violation, target EV value {targetEv} cannot exceed 1.0 (100% RTP).";

            if (weight < 0.1 || weight > 10)
                return "difficulty must be between 0.1 and 10 for now.";

            return null;
        }

        if (typeId == "G")
        {
            if (parts.Length != 4)
                return $"Gamma profile format error. Expected 4 parameters, but found {parts.Length}.";

            if (!parts[1].TryParseDouble(out var weight) || !double.IsFinite(weight) || weight <= 0)
                return $"inverse risk weight value '{parts[1]}' is not valid, value must be a number greater than 0.";

            if (!parts[2].TryParseDouble(out var lossRate) || !double.IsFinite(lossRate) || lossRate < 0 || lossRate >= 1.0)
                return $"loss rate percentage '{parts[2]}' is not valid, value must be between 0.0 and 1.0.";

            if (!parts[3].TryParseDouble(out var targetEv) || !double.IsFinite(targetEv) || targetEv <= 0)
                return $"target EV calculation setup value '{parts[3]}' is not valid, value must be a number greater than 0.";

            if (targetEv > 1.0)
                return $"house protection violation, target EV value {targetEv} cannot exceed 1.0 (100% RTP).";

            if (weight < 0.1 || weight > 10)
                return "difficulty must be between 0.1 and 10 for now.";

            return null;
        }

        return $"distribution type {typeId} is not valid, type must be B for beta or G for gamma.";
    }
}

[ShopCommand]
public class ShopListCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^my (?<choice>loans|assets|investments|rtp)$", RegexOptions.IgnoreCase),
        new Regex(@"^list (?<choice>loans|assets|investments|rtp)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop list (?<choice>loans|assets|investments|rtp)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!my <loans|assets|investments|rtp> to view your shop loans, assets, investments, or RTP stats.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);

        if (!arguments.TryGetValue("choice", out var choice))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, not enough arguments. !list <loans|assets|investments|rtp>", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        switch (choice.Value.ToLowerInvariant())
        {
            case "loans":
                await shop.PrintLoansListAsync(gambler, ctx);
                break;
            case "assets":
                await shop.PrintAssetsAsync(gambler, ctx);
                break;
            case "investments":
                await shop.PrintInvestmentsAsync(gambler, ctx);
                break;
            case "rtp":
                await shop.PrintRtpAsync(gambler, ctx);
                break;
            default:
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid choice. !list <loans|assets|investments|rtp>", autoDeleteAfter: TimeSpan.FromSeconds(10));
                break;
        }
    }
}

[ShopCommand]
public class ShopSellCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^sell (?<id>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop sell (?<id>\d+)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!sell <id> to sell an asset by its ID.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 5,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("id", out var id) || !id.Value.TryParseInt(out var item))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, need a valid item ID of the item you want to sell. !sell <id>", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        
        await botInstance.BotServices.KasinoShop!.ProcessAssetSaleAsync(gambler, item, ctx);
    }
}

[ShopCommand]
public class BegCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^beg$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!beg to beg for a loan.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(60)
    };
    public SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.Public;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        await botInstance.BotServices.KasinoShop!.ProcessBegAsync(gambler, ctx);
    }
}

[ShopCommand]
public class StopBegCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^stop beg$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!stop beg to stop begging for a loan.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(60)
    };
    public SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.Public;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.ProcessStopBegAsync(gambler, ctx);
    }
}

[ShopCommand]
public class LoanCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^loan (?<receiver>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^loan$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!loan to list your active loans, or !loan <userId> <amount> to lend to a player.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("receiver", out var receiver) || !arguments.TryGetValue("amount", out var amount))
        {
            await shop.PrintLoansListAsync(gambler, ctx);
            return;
        }

        if (!receiver.Value.TryParseInt(out var recipientKfId))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid user ID.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (!amount.Value.TryParseDecimal(out var loanAmount) || loanAmount <= 0)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid loan amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await shop.ProcessLoanAsync(recipientKfId, loanAmount, gambler, ctx);
    }
}

[ShopCommand]
public class RepaymentCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^repay (?<receiver>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^repay$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!repay <userId> <amount> to repay a loan you owe to a player.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("receiver", out var receiver) || !arguments.TryGetValue("amount", out var amount))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, not enough arguments. !repay <id> <amount>", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (!receiver.Value.TryParseInt(out var lenderKfId))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid user ID.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (!amount.Value.TryParseDecimal(out var amountToPay) || amountToPay <= 0)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid repayment amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await botInstance.BotServices.KasinoShop!.ProcessRepaymentAsync(gambler, lenderKfId, amountToPay, ctx);
    }
}

[ShopCommand]
public class ShopSmashableCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop buy assets (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop buy smashable (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop assets (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop smashable (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop smashable$", RegexOptions.IgnoreCase),
        new Regex(@"^shop assets$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop smashable to browse smashable items, or !shop smashable <1-3> to buy one.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("num", out var num))
        {
            await shop.PrintSmashableShopAsync(gambler, ctx);
            return;
        }

        if (!num.Value.TryParseInt(out var smashable) || smashable < 1 || smashable > 3)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid smashable pick, must pick 1, 2, or 3.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await shop.ProcessSmashablePurchaseAsync(gambler, smashable, ctx);
    }
}

[ShopCommand]
public class PayTaxesCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^pay taxes (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^pay taxes$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!pay taxes to view owed taxes, or !pay taxes <amount> to pay taxes on your house.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("amount", out var amount))
        {
            var taxedAssets = await shop.GetTaxedAssetsAsync(gambler, ctx);
            if (string.IsNullOrEmpty(taxedAssets))
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, you don't owe any taxes on anything.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you owe the following taxes:[br]{taxedAssets}",
                autoDeleteAfter: TimeSpan.FromSeconds(30));
            return;
        }

        if (!amount.Value.TryParseDecimal(out var amountVal))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid tax payment amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await shop.ProcessTaxPaymentAsync(gambler, amountVal, ctx);
    }
}

[ShopCommand]
public class ShopInvestmentsCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^buy investments (?<num>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy investments (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy investments$", RegexOptions.IgnoreCase),
        new Regex(@"^shop investments (?<num>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop investments (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop investments$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop investments to view investment prices, or !shop investments <1-3> [amount] to buy gold, silver, or a house.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("num", out var num))
        {
            await shop.PrintInvestmentPricesAsync(ctx);
            return;
        }

        if (!num.Value.TryParseInt(out var item) || item < 1 || item > 3)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid pick, must pick 1, 2, or 3.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        decimal? investment = null;
        if (arguments.TryGetValue("amount", out var amount))
        {
            if (!amount.Value.TryParseDecimal(out var parsedAmount))
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid investment amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            investment = parsedAmount;
        }

        await shop.ProcessInvestmentAsync(gambler, item, investment, ctx);
    }
}

[ShopCommand]
public class ShopUpdateGamblerCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop update gambler$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop update gambler to update your shop profile to your new gambler ID.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.UpdateGamblerAsync(gambler, ctx);
    }
}

[ShopCommand]
public class ShopShoeCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop buy shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop shoes$", RegexOptions.IgnoreCase),
        new Regex(@"^buy shoes$", RegexOptions.IgnoreCase),
        new Regex(@"^shop buy shoes$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop shoes to view today's shoe market, or !shop shoes <1-3> to buy a pair.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);

        if (!arguments.TryGetValue("num", out var num))
        {
            await shop.PrintShoeMarketAsync(gambler, ctx);
            return;
        }

        if (!num.Value.TryParseInt(out var shoe) || shoe < 1 || shoe > 3)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid shoe pick, must pick 1, 2, or 3.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await shop.ProcessShoePurchaseAsync(gambler, shoe, ctx);
    }
}

/// <summary>
/// Used to open a case, or show the price.
/// </summary>
[ShopCommand]
public class ShopCaseCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^case$", RegexOptions.IgnoreCase),
        new Regex(@"^cases$", RegexOptions.IgnoreCase),
        new Regex(@"^shop case$", RegexOptions.IgnoreCase),
        new Regex(@"^(?<open>open) case$", RegexOptions.IgnoreCase),
        new Regex(@"^shop (?<open>open) case$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!case to see what a case costs, or !open case to open one.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 5,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);

        if (arguments.TryGetValue("open", out var open) && open.Success)
            await shop.ProcessCaseOpeningAsync(gambler, ctx);
        else
            await shop.PrintCaseAsync(gambler, ctx);
    }
}

/// <summary>
/// Used to equip a skin, or display your skins if no argument is provided.
/// </summary>
[ShopCommand]
public class ShopEquipCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^my skins$", RegexOptions.IgnoreCase),
        new Regex(@"^equip$", RegexOptions.IgnoreCase),
        new Regex(@"^equip (?<id>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop equip (?<id>\d+)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!my skins to see your skins and what they do, or !equip <id> to equip one.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 5,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);

        if (!arguments.TryGetValue("id", out var id) || !id.Value.TryParseInt(out var skinId))
        {
            await shop.PrintSkinsAsync(gambler, ctx);
            return;
        }

        await shop.ProcessEquipSkinAsync(gambler, skinId, ctx);
    }
}

[ShopCommand]
public class ShopStakeCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^stake$", RegexOptions.IgnoreCase),
        new Regex(@"^shop stake$", RegexOptions.IgnoreCase),
        new Regex(@"^stake (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop stake (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!stake <amount> to stake your Krypto for market swings.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("amount", out var amount))
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, stake your crypto to take advantage of market swings. !stake <amount>",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (!amount.Value.TryParseDecimal(out var stakeAmount) || stakeAmount <= 0)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid stake amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await botInstance.BotServices.KasinoShop!.ProcessStakeAsync(gambler, stakeAmount, ctx);
    }
}

[ShopCommand]
public class ShopUnstakeCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^unstake$", RegexOptions.IgnoreCase),
        new Regex(@"^shop unstake$", RegexOptions.IgnoreCase),
        new Regex(@"^unstake (?<all>all)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop unstake (?<all>all)$", RegexOptions.IgnoreCase),
        new Regex(@"^unstake (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop unstake (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^unstake id (?<id>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop unstake id (?<id>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^unstake id (?<id>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop unstake id (?<id>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!unstake <amount|all> or !unstake id <id> [amount] to withdraw staked Krypto.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        var containsId = arguments.TryGetValue("id", out var id);
        var containsAmount = arguments.TryGetValue("amount", out var amount);
        var containsAll = arguments.TryGetValue("all", out _);

        if (!containsId && !containsAmount && !containsAll)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you must specify an id or amount to unstake, or all to unstake everything. !shop unstake id <id> <amount> !shop unstake all !shop unstake <amount> !shop unstake id <id>",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        int? unstakeId = null;
        if (containsId)
        {
            if (!id!.Value.TryParseInt(out var parsedId))
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid stake ID.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            unstakeId = parsedId;
        }

        decimal? amountUnstake = null;
        if (containsAmount)
        {
            if (!amount!.Value.TryParseDecimal(out var parsedAmount))
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid unstake amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            amountUnstake = parsedAmount;
        }

        await botInstance.BotServices.KasinoShop!.ProcessUnstakeAsync(gambler, amountUnstake, unstakeId, containsAll, ctx);
    }
}

[ShopCommand]
public class SmashCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^smash$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!smash to destroy one of your smashable assets and show your lenders you're really gonna do it dewd!";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };
    public SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.Public;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        
        var gambler = await user.GetGamblerAsync(ct: ctx);
        await botInstance.BotServices.KasinoShop!.ProcessSmashAsync(gambler, ctx);
    }
}

[ShopCommand]
public class SponsorShipCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop sponsorship$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop sponsorship to opt in to a Kasino sponsorship.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.ProcessSponsorshipAsync(gambler, ctx);
    }
}

[ShopCommand]
public class SponsorShipBonusCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^sponsor bonus$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!sponsor bonus to claim your sponsorship bonus.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.ProcessSponsorBonusAsync(gambler, ctx);
    }
}

[ShopCommand]
public class EndSponsorShipCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop end sponsorship$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop end sponsorship to end your active Kasino sponsorship.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.ProcessSponsorshipEndAsync(gambler, ctx);
    }
}

[ShopCommand]
public class PsychosisCheckCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop psychosis$", RegexOptions.IgnoreCase),
        new Regex(@"^schizo check$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop psychosis (or !schizo check) to check if you are currently in any state of psychosis.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.CheckPsychosisAsync(gambler, ctx);
    }
}

[ShopCommand]
public class ShopRehabCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop rehab$", RegexOptions.IgnoreCase),
        new Regex(@"^shop rehab (?<confirm>confirm)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop rehab to see the price, or !shop rehab confirm to check in and clear your crack tolerance and psychosis.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.ProcessRehabAsync(gambler, arguments.TryGetValue("confirm", out _), ctx);
    }
}

[ShopCommand]
public class ShopDrugsCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop drugs (?<num>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy drugs (?<num>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^smoke (?<choice>weed|nugs|floor nugs) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^smoke (?<choice>crack)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop drugs (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy drugs (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop drugs$", RegexOptions.IgnoreCase),
        new Regex(@"^buy drugs$", RegexOptions.IgnoreCase),
        new Regex(@"^(?<relapse>call derrick) (?<confirm>confirm)$", RegexOptions.IgnoreCase),
        new Regex(@"^(?<relapse>call derrick)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop drugs to view drug prices, !smoke crack or !shop drugs 1 to buy crack, !smoke <weed|nugs> <amount> (or !shop drugs <2|3> <amount>), or !call derrick to relapse.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (arguments.TryGetValue("relapse", out _))
        {
            if (arguments.TryGetValue("confirm", out _))
            {
                await shop.ProcessRelapseAsync(gambler, ctx);
                return;
            }

            var relapsePrice = await shop.GetRelapsePriceAsync(gambler, ctx);
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, calling Derrick to relapse will cost {await relapsePrice.FormatKasinoCurrencyAsync()}. Use !call derrick confirm to proceed.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (arguments.TryGetValue("num", out var num))
        {
            if (!num.Value.TryParseInt(out var drug))
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid drug choice.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            if (drug == 1)
            {
                await shop.ProcessDrugUseAsync(gambler, drug, amount: null, ctx);
                return;
            }

            if (!arguments.TryGetValue("amount", out var amountArg))
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, you must specify how much drug you want to buy. !smoke <weed/nugs> <amount> !shop drugs <2/3> <amount>",
                    autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            if (!amountArg.Value.TryParseDecimal(out var amount) || amount < 1)
            {
                var errorMessage = "you have to spend money to buy drugs.";
                if (drug == 3)
                {
                    errorMessage = "you must smoke at least 1 floor nug.";
                }
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, {errorMessage}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            if (drug == 3)
                amount = decimal.Truncate(amount);

            await shop.ProcessDrugUseAsync(gambler, drug, amount, ctx);
            return;
        }

        if (arguments.TryGetValue("choice", out var choice))
        {
            var ch = choice.Value.ToLowerInvariant();
            if (ch == "crack")
            {
                await shop.ProcessDrugUseAsync(gambler, drugType: 1, amount: null, ctx);
                return;
            }

            if (!arguments.TryGetValue("amount", out var amountArg))
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, you must specify how much drug you want to buy. !smoke <weed/nugs> <amount> !shop drugs <2/3> <amount>",
                    autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            if (!amountArg.Value.TryParseDecimal(out var amount))
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid drug amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            int drug;
            if (ch == "weed")
            {
                drug = 2;
            }
            else
            {
                drug = 3;
                amount = decimal.Truncate(amount);
            }

            if (amount < 1)
            {
                var errorMessage = "you have to spend money to buy drugs.";
                if (drug == 3)
                {
                    errorMessage = "you must smoke at least 1 floor nug.";
                }
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, {errorMessage}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            await shop.ProcessDrugUseAsync(gambler, drug, amount, ctx);
            return;
        }

        await shop.PrintDrugMarketAsync(gambler, ctx);
    }
}

[ShopCommand]
public class ShopCarCommand : ICommand
{
    private const string InvalidCarChoiceMessage = "invalid car choice, must pick 1, 2, 3, or 4 (civic, audi, bentley, bmw).";

    public List<Regex> Patterns =>
    [
        new Regex(@"^buy car (?<choice>civic|type r|type-r|bentley|BMW|Audi)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop car (?<choice>civic|type r|type-r|bentley|BMW|Audi)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop car (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy car (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop car$", RegexOptions.IgnoreCase),
        new Regex(@"^buy car$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!shop car to list available cars, or !shop car <1-4|civic|type r|audi|bentley|bmw> to buy one.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (arguments.TryGetValue("num", out var num))
        {
            if (!num.Value.TryParseInt(out var carIndex))
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, {InvalidCarChoiceMessage}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            Models.Cars? carType = carIndex switch
            {
                1 => Models.Cars.Civic,
                2 => Models.Cars.Audi,
                3 => Models.Cars.Bentley,
                4 => Models.Cars.Bmw,
                _ => null
            };

            if (carType == null)
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, {InvalidCarChoiceMessage}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            await shop.ProcessCarPurchaseAsync(gambler, carType.Value, ctx);
            return;
        }

        if (arguments.TryGetValue("choice", out var choice))
        {
            Models.Cars? carType = choice.Value.ToLowerInvariant() switch
            {
                "civic" or "type r" or "type-r" => Models.Cars.Civic,
                "audi" => Models.Cars.Audi,
                "bentley" => Models.Cars.Bentley,
                "bmw" => Models.Cars.Bmw,
                _ => null
            };

            if (carType == null)
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, {InvalidCarChoiceMessage}", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            await shop.ProcessCarPurchaseAsync(gambler, carType.Value, ctx);
            return;
        }

        await shop.PrintCarListAsync(ctx);
    }
}

[ShopCommand]
public class ShopDepositCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop deposit (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop depo (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^deposit (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^depo (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop deposit$", RegexOptions.IgnoreCase),
        new Regex(@"^shop depo$", RegexOptions.IgnoreCase),
        new Regex(@"^deposit$", RegexOptions.IgnoreCase),
        new Regex(@"^depo$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!deposit to check your balance, or !deposit <amount> to deposit into Kasino.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(5)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("amount", out var amount))
        {
            await shop.PrintBalanceAsync(gambler, ctx);
            return;
        }

        if (!amount.Value.TryParseDecimal(out var depo))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid deposit amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await shop.ProcessDepositAsync(gambler, depo, ctx);
    }
}

[ShopCommand]
public class ShopCarJobCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^work job$", RegexOptions.IgnoreCase),
        new Regex(@"^shop job$", RegexOptions.IgnoreCase),
        new Regex(@"^shop work$", RegexOptions.IgnoreCase),
        new Regex(@"^work$", RegexOptions.IgnoreCase),
        new Regex(@"^job$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!work (or !job) to work a shift if you own a car.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        var gambler = await user.GetGamblerAsync(ct: ctx);
        await botInstance.BotServices.KasinoShop!.ProcessWorkJobAsync(gambler, ctx);
    }
}

[ShopCommand]
public class ShopWithdrawCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^withdraw (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^withdraw$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!withdraw to check balance and wager requirements, or !withdraw <amount> to withdraw from Kasino to the shop.";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(5)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        var shop = botInstance.BotServices.KasinoShop!;
        var gambler = await user.GetGamblerAsync(ct: ctx);
        var minWithdraw = await shop.GetMinimumWithdrawAsync(ctx);
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("amount", out var amount))
        {
            var (wagerMet, remaining) = await shop.GetWagerRequirementStatusAsync(gambler, ctx);
            var wagerLock = string.Empty;
            if (!wagerMet)
            {
                wagerLock = $", and you need to finish your wager requirement before you can withdraw. {await remaining.FormatKasinoCurrencyAsync()} remaining to be wagered before you can withdraw.";
            }

            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you can withdraw from your kasino balance of {await gambler.Balance.FormatKasinoCurrencyAsync()}. You must withdraw a minimum of {await minWithdraw.FormatKasinoCurrencyAsync()}{wagerLock}.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (!amount.Value.TryParseDecimal(out var withdraw))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid withdraw amount.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (withdraw < minWithdraw)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you must withdraw a minimum of {await minWithdraw.FormatKasinoCurrencyAsync()}.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await shop.ProcessWithdrawAsync(gambler, withdraw, ctx);
    }
}

/// <summary>
/// Rigging controls
/// </summary>
[ShopCommand]
public class FlipSwitchCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^flip switch$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!flip switch to toggle the rigging switch.";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.ProcessRiggingAsync(Models.Rigging.Switch, ct: ctx);
    }
}

[ShopCommand]
public class PushButtonCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^push button$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!push button to reset the rigging house edge modifier to 0.";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.ProcessRiggingAsync(Models.Rigging.Button, ct: ctx);
    }
}

[ShopCommand]
public class PullLeverCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^pull lever$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!pull lever to pull the rigging lever.";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.ProcessRiggingAsync(Models.Rigging.Lever, ct: ctx);
    }
}

[ShopCommand]
public class DialCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^dial (?<choice>up|down)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!dial <up|down> to nudge the rigging house edge modifier up or down.";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("choice", out var choice)) return;
        var dialUp = choice.Value.Equals("up", StringComparison.OrdinalIgnoreCase);
        await botInstance.BotServices.KasinoShop!.ProcessRiggingAsync(Models.Rigging.Dial, dialUp: dialUp, ct: ctx);
    }
}

[ShopCommand]
public class KeypadCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^keypad (?<num>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!keypad <number> to set the rigging house edge modifier (values above the configured negative offset represent negative values).";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        if (!arguments.TryGetValue("num", out var num) || !num.Value.TryParseDecimal(out var number))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid keypad value.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        
        await botInstance.BotServices.KasinoShop!.ProcessRiggingAsync(Models.Rigging.Keypad, keypadValue: number, ct: ctx);
    }
}

[ShopCommand]
public class PanelCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^panel$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "!panel to display the current rigging panel state.";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments, CancellationToken ctx)
    {
        if (message is { RoomType: RoomType.Public, MessageUuid: not null })
        {
            await botInstance.KfClient.DeleteMessageAsync(message.MessageUuid, ct: ctx);
        }
        await botInstance.BotServices.KasinoShop!.PrintRiggingStateAsync(ctx);
    }
}
