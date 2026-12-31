using System.Globalization;
using System.Text.RegularExpressions;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Services;
using KfChatDotNetBot.Settings;

namespace KfChatDotNetBot.Commands.Kasino;
[KasinoCommand] public class ShopGlobalResetCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^admin shop global reset", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(120)
    };
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }

        await botInstance.BotServices.KasinoShop.ResetProfiles();
    }
}
[KasinoCommand] public class ShopGlobalLoanResetCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^admin shop global loan reset", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(120)
    };


    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }

        await botInstance.BotServices.KasinoShop.ResetAllLoans();
    }
}

[KasinoCommand] public class ShopHelpCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop help$", RegexOptions.IgnoreCase),
        new Regex(@"^help shop$", RegexOptions.IgnoreCase),
        new Regex(@"^shop$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(120)
    };

    private const string KasinoShopHelpLink = "https://i.ddos.lgbt/raw/pgTFLJ.html";
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments, CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        await botInstance.SendChatMessageAsync(
            $"{user.FormatUsername()} - Kasino Shop Help Tool: {KasinoShopHelpLink}", autoDeleteAfter: TimeSpan.FromSeconds(15));
        //just gonna link to an html hosted on iddos
    }
}

[KasinoCommand] public class ShopSetDifficultyCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop difficulty (?<betstr>.*)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop difficulty", RegexOptions.IgnoreCase)
    ];

    public string? HelpText => "Set your difficulty for cecil based games using the cecil tool";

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
        var cleanupDelay = TimeSpan.FromSeconds(10);
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }

        bool shopActive = botInstance.BotServices.KasinoShop != null;
        if (!shopActive)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        
        
        

        if (!arguments.TryGetValue("betstr", out var betstr))
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, use the cecil tool to set your difficulty. https://i.ddos.lgbt/raw/CecilHelper.html", autoDeleteAfter: cleanupDelay);
            return;
        }
        //validate difficulty string
        
        string diff = betstr.Value;
        if (diff.ToUpper() == "DEFAULT")
        {
            botInstance.BotServices.KasinoShop!.Gambler_Profiles[user.KfId].Difficulty = "";
            await botInstance.BotServices.KasinoShop.SaveProfiles();
            await botInstance.SendChatMessageAsync($"{gambler.User.FormatUsername()}, difficulty successfully reset.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var parts = diff.Trim().Split(':');
        string typeId = parts[0].ToUpper(CultureInfo.InvariantCulture);

        if (typeId != "B" && typeId != "G")
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, distribution type {typeId} is not valid, type must be B for beta or G for gamma.", autoDeleteAfter: cleanupDelay);
            return;
        }
        if (typeId == "B")
        {
            if (parts.Length != 5)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, Beta profile format error. Expected 5 parameters, but found {parts.Length}.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (!double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double weight) || weight <= 0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, volatility weight value '{parts[1]}' is not valid, value must be a number greater than 0.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (!double.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out double maxWin) || maxWin <= 1.0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, Max Win value '{parts[2]}' is not valid, value must be a number greater than 1.0x.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (!double.TryParse(parts[3], NumberStyles.Any, CultureInfo.InvariantCulture, out double lossRate) || lossRate < 0 || lossRate >= 1.0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, loss rate percentage '{parts[3]}' is not valid, value must be between 0.0 and 1.0.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (!double.TryParse(parts[4], NumberStyles.Any, CultureInfo.InvariantCulture, out double targetEv) || targetEv <= 0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, target EV calculation setup value '{parts[4]}' is not valid, value must be a number greater than 0.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (maxWin > 10000)
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, maximum max win is 10,000x for now.", autoDeleteAfter: cleanupDelay);
                return;
            }
            if (targetEv > 1.0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, house protection violation, target EV value {targetEv} cannot exceed 1.0 (100% RTP).", autoDeleteAfter: cleanupDelay);
                return;
            }
            if (weight < 0.1 || weight > 10)
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, difficulty must be between 0.1 and 10 for now.", autoDeleteAfter: cleanupDelay);
                return;
            }
        }
        // --- Gamma Validation: G:[weight]:[lossRate]:[targetEv] ---
        else if (typeId == "G")
        {
            if (parts.Length != 4)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, Gamma profile format error. Expected 4 parameters, but found {parts.Length}.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (!double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double weight) || weight <= 0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, inverse risk weight value '{parts[1]}' is not valid, value must be a number greater than 0.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (!double.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out double lossRate) || lossRate < 0 || lossRate >= 1.0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, loss rate percentage '{parts[2]}' is not valid, value must be between 0.0 and 1.0.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (!double.TryParse(parts[3], NumberStyles.Any, CultureInfo.InvariantCulture, out double targetEv) || targetEv <= 0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, target EV calculation setup value '{parts[3]}' is not valid, value must be a number greater than 0.", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (targetEv > 1.0)
            {
                await botInstance.SendChatMessageAsync(
                    $"{user.FormatUsername()}, house protection violation, target EV value {targetEv} cannot exceed 1.0 (100% RTP).", autoDeleteAfter: cleanupDelay);
                return;
            }

            if (weight < 0.1 || weight > 10)
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, difficulty must be between 0.1 and 10 for now.", autoDeleteAfter: cleanupDelay);
                return;
            }
        }
        
        botInstance.BotServices.KasinoShop!.Gambler_Profiles[user.KfId].Difficulty = diff;
        await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, difficulty successfully set.", autoDeleteAfter: cleanupDelay);
        await botInstance.BotServices.KasinoShop.SaveProfiles();



    }
}

[KasinoCommand] public class ShopListCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^my (?<choice>loans|assets|investments|rtp)$", RegexOptions.IgnoreCase),
        new Regex(@"^list (?<choice>loans|assets|investments|rtp)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop list (?<choice>loans|assets|investments|rtp)$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(120)
    };

    
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments, CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        if (!arguments.TryGetValue("choice", out var choice))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, not enough arguments. !list <loans|assets|investments|rtp>", autoDeleteAfter: cleanupDelay);
            return;
        }

        switch (choice.Value.ToLower())
        {
            case "loans":
                await botInstance.BotServices.KasinoShop.PrintLoansList(gambler);
                break;
            case "assets":
                await botInstance.BotServices.KasinoShop.PrintAssets(gambler);
                break;
            case "investments":
                await botInstance.BotServices.KasinoShop.PrintInvestments(gambler);
                break;
            case "rtp":
                await botInstance.BotServices.KasinoShop.PrintRtp(gambler);
                break;
            default: await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid choice. !list <loans|assets|investments|rtp>", autoDeleteAfter: cleanupDelay); return;
        }
    }
}

[KasinoCommand] public class ShopSellCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^sell (?<id>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop sell (?<id>\d+)$", RegexOptions.IgnoreCase),
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 5,
        Window = TimeSpan.FromSeconds(60)
    };


    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        if (!arguments.TryGetValue("id", out var id))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, need the item ID of the item you want to sell. !sell <id>", autoDeleteAfter: cleanupDelay);
            return;
        }
        int item = Convert.ToInt32(id.Value);
        await botInstance.BotServices.KasinoShop.ProcessAssetSale(gambler, item);
    }
}
[KasinoCommand] public class BegCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^beg$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(60)
    };
    public SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.Public;
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments, CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        await botInstance.BotServices.KasinoShop.ProcessBeg(gambler);
    }
}

[KasinoCommand] public class StopBegCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^stop beg$", RegexOptions.IgnoreCase)
        
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(60)
    };
    public SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.Public;
    
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments, CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        await botInstance.BotServices.KasinoShop.ProcessStopBeg(gambler);
    }
}

[KasinoCommand] public class LoanCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^loan (?<reciever>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^loan$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments, CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        if (!arguments.TryGetValue("reciever", out var reciever) || !arguments.TryGetValue("amount", out var amount)) //list users active loans
        {
            await botInstance.BotServices.KasinoShop.PrintLoansList(gambler);
            //await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, not enough arguments. !loan <id> <amount>", autoDeleteAfter: cleanupDelay);
            return;
        }
        int id = Convert.ToInt32(reciever.Value);
        if (!botInstance.BotServices.KasinoShop.Gambler_Profiles.ContainsKey(id))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, could not find a kasino shop profile for {id}.", autoDeleteAfter: cleanupDelay);
            return;
        }
        
        await botInstance.BotServices.KasinoShop.ProcessLoan(id, Convert.ToDecimal(amount.Value), gambler, gambler.Id);
    }
}

[KasinoCommand] public class RepaymentCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^repay (?<reciever>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^repay$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!beg to beg for a loan";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        if (!arguments.TryGetValue("reciever", out var reciever) || !arguments.TryGetValue("amount", out var amount))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, not enough arguments. !repay <id> <amount>", autoDeleteAfter: cleanupDelay);
            return;
        }
        int id = Convert.ToInt32(reciever.Value);
        if (!botInstance.BotServices.KasinoShop.Gambler_Profiles.ContainsKey(id))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, could not find a kasino shop profile for {id}.", autoDeleteAfter: cleanupDelay);
            return;
        }
        decimal amountToPay = Convert.ToDecimal(amount.Value);

        await botInstance.BotServices.KasinoShop.ProcessRepayment(gambler, user, id, amountToPay);
    }
}


[KasinoCommand] public class ShopSmashableCommand : ICommand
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
    public string? HelpText => "!shop to get a list of shop commands";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        if (!arguments.TryGetValue("num", out var num))
        {
            await botInstance.BotServices.KasinoShop.PrintSmashableShop(gambler);
            return;
        }
        int smashable = Convert.ToInt32(num.Value);
        if (smashable < 1 || smashable > 3)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid smashable pick, must pick 1, 2, or 3.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await botInstance.BotServices.KasinoShop.ProcessSmashablePurchase(gambler, smashable);
    }
}

[KasinoCommand]
public class PayTaxesCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^pay taxes (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^pay taxes$", RegexOptions.IgnoreCase)
    ];

    public string? HelpText =>
        "!pay taxes <amount> to pay taxes on your house";

    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);

    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        if (!arguments.TryGetValue("amount", out var amount))
        {
            string taxedAssets = await botInstance.BotServices.KasinoShop!.GetTaxedAssets(gambler);
            if (taxedAssets == "")
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, you don't owe any taxes on anything.",  autoDeleteAfter: cleanupDelay);
                return;
            }
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, you owe the following taxes:[br]{taxedAssets}", autoDeleteAfter: cleanupDelay*3);
            return;
        }
        decimal amountVal = Convert.ToDecimal(amount.Value);
        await botInstance.BotServices.KasinoShop!.ProcessTaxPayment(gambler, amountVal);

    }

}

[KasinoCommand] public class ShopInvestmentsCommand : ICommand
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
    public string? HelpText => "!shop investments to look at the investments for sale. 1 2 or 3 and an optional amount at the end to buy the investment (default you will buy 1)";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        if (!arguments.TryGetValue("num", out var num))
        {
            await botInstance.SendChatMessageAsync($"1: Gold - ${KasinoShop.GoldBasePriceOz}KKK/oz[br]" +
                                                   $"2: Silver - ${KasinoShop.SilverBasePriceOz}KKK/oz[br]" +
                                                   $"3: House - ${KasinoShop.BaseHousePrice} KKK", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }
        int item = Convert.ToInt32(num.Value);
        decimal investment;
        if (!arguments.TryGetValue("amount", out var amount))
        {
            switch (item)
            {
                case 1: investment = 300000; break;
                case 2: investment = 10000; break;
                case 3: investment = 100000000; break;
                default: await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid pick, must pick 1, 2, or 3.", autoDeleteAfter: cleanupDelay); return;
            }
        }
        else investment = Convert.ToDecimal(amount.Value);
        
        await botInstance.BotServices.KasinoShop.ProcessInvestment(gambler, item, investment);
    }
}

[KasinoCommand] public class ShopUpdateGambler : ICommand
{
    public List<Regex> Patterns => [new Regex(@"^shop update gambler$", RegexOptions.IgnoreCase)];
    public string? HelpText => "update profile to new gambler id if you abandon your gambler account";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };
    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments, CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        await botInstance.BotServices.KasinoShop.UpdateGambler(gambler);
    }
}

[KasinoCommand] public class ShopShoeCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop buy shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop buy shoes (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop shoes$", RegexOptions.IgnoreCase),
        new Regex(@"^buy shoes$", RegexOptions.IgnoreCase),
        new Regex(@"^shop buy shoes$", RegexOptions.IgnoreCase),
    ];
    public string? HelpText => "!shop investments to look at the investments for sale. 1 2 or 3 and an optional amount at the end to buy the investment (default you will buy 1)";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        
        if (!arguments.TryGetValue("num", out var num))
        {
            await botInstance.BotServices.KasinoShop.PrintShoeMarket(gambler);
            return;
        }
        
        int shoe = Convert.ToInt32(num.Value);
        if (shoe < 1 || shoe > 3)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid shoe pick, must pick 1, 2, or 3.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await botInstance.BotServices.KasinoShop.ProcessShoePurchase(gambler, shoe);
    }
}

/// <summary>
/// Used to open a case, or show the price
/// </summary>
[KasinoCommand] public class ShopCaseCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^case$", RegexOptions.IgnoreCase),
        new Regex(@"^cases$", RegexOptions.IgnoreCase),
        new Regex(@"^shop case$", RegexOptions.IgnoreCase),
        new Regex(@"^(?<open>open) case$", RegexOptions.IgnoreCase),
        new Regex(@"^shop (?<open>open) case$", RegexOptions.IgnoreCase),
    ];
    public string? HelpText => "!case to see what a case costs, !open case to open one";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 5,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        if (arguments.TryGetValue("open", out var open) && open.Success)
            await botInstance.BotServices.KasinoShop.ProcessCaseOpening(gambler);
        else await botInstance.BotServices.KasinoShop.PrintCase(gambler);
    }
}

/// <summary>
/// Used to equip a skin, or display your skins if no argument is provided
/// </summary>
[KasinoCommand] public class ShopEquipCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^my skins$", RegexOptions.IgnoreCase),
        new Regex(@"^equip$", RegexOptions.IgnoreCase),
        new Regex(@"^equip (?<id>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop equip (?<id>\d+)$", RegexOptions.IgnoreCase),
    ];
    public string? HelpText => "!my skins to see your skins and what they do, !equip <id> to equip one";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 5,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        if (!arguments.TryGetValue("id", out var id) || !int.TryParse(id.Value, out var skinId))
        {
            await botInstance.BotServices.KasinoShop.PrintSkins(gambler);
            return;
        }

        await botInstance.BotServices.KasinoShop.ProcessEquip(gambler, skinId);
    }
}

[KasinoCommand] public class ShopStakeCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^stake$", RegexOptions.IgnoreCase),
        new Regex(@"^shop stake$", RegexOptions.IgnoreCase),
        new Regex(@"^stake (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop stake (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
    ];
    public string? HelpText => "!shop investments to look at the investments for sale. 1 2 or 3 and an optional amount at the end to buy the investment (default you will buy 1)";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        if (!arguments.TryGetValue("amount", out var amount))
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, stake your crypto to take advantage of market swings. Minimum stake time: 1 week. !stake <amount>", autoDeleteAfter: cleanupDelay);
            return;
        }
        
        await botInstance.BotServices.KasinoShop.ProcessStake(gambler, Convert.ToDecimal(amount.Value));
    }
}


[KasinoCommand] public class ShopUnstakeCommand : ICommand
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
        new Regex(@"^shop unstake id (?<id>\d+) (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
    ];
    public string? HelpText => "!shop investments to look at the investments for sale. 1 2 or 3 and an optional amount at the end to buy the investment (default you will buy 1)";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        bool containsId = arguments.TryGetValue("id", out var id);
        bool containsAmount = arguments.TryGetValue("amount", out var amount);
        bool containsAll = arguments.TryGetValue("all", out var all);
        decimal amountUnstake = -1;
        int unstakeId = -1;
        if (containsId) unstakeId = Convert.ToInt32(id!.Value);
        if (containsAmount) amountUnstake = Convert.ToDecimal(amount!.Value);
        if (!containsId && !containsAmount && !containsAll)
        {
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you must specify an id or amount to unstake, or all to unstake everything. !shop unstake id <id> <amount> !shop unstake all !shop unstake <amount> !shop unstake id <id>",
                autoDeleteAfter: cleanupDelay);
            return;
        }

        await botInstance.BotServices.KasinoShop.UnStake(gambler, amountUnstake, unstakeId, containsAll);
    }
}

[KasinoCommand] public class SmashCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^smash", RegexOptions.IgnoreCase),
    ];
    
    public string? HelpText => "destroy your <asset>, show your loaners you're really gonna do it dewd!!!";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };
    public SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.Public;

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        await botInstance.BotServices.KasinoShop.ProcessSmash(gambler);
    }
}

[KasinoCommand] public class SponsorShipCommand : ICommand
{
    public List<Regex> Patterns => [new Regex(@"^shop sponsorship$", RegexOptions.IgnoreCase)];
    public string? HelpText => "buy drugs";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        await botInstance.BotServices.KasinoShop.ProcessSponsorship(gambler);
    }
}

[KasinoCommand] public class SponsorShipBonusCommand : ICommand
{
    public List<Regex> Patterns => [new Regex(@"^sponsor bonus$", RegexOptions.IgnoreCase)];
    public string? HelpText => "buy drugs";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        await botInstance.BotServices.KasinoShop.ProcessSponsorBonus(gambler);
    }
}

[KasinoCommand] public class EndSponsorShipCommand : ICommand
{
    public List<Regex> Patterns => [new Regex(@"^shop end sponsorship$", RegexOptions.IgnoreCase)];
    public string? HelpText => "buy drugs";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        await botInstance.BotServices.KasinoShop.ProcessSponsorshipEnd(gambler);
    }
}

[KasinoCommand] public class PsychosisCheckCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop psychosis$", RegexOptions.IgnoreCase),
        new Regex(@"^schizo check$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "Checks to see if the user is currently in any state of psychosis";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user,
        GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        await botInstance.BotServices.KasinoShop.PsychosisCheck(gambler);
    }
}
[KasinoCommand] public class ShopRehabCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^shop rehab$", RegexOptions.IgnoreCase),
        new Regex(@"^shop rehab (?<confirm>confirm)$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!shop rehab to see the price, !shop rehab confirm to check in. clears your crack tolerance and psychosis, but you cannot use drugs until it is over";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        await botInstance.BotServices.KasinoShop.ProcessRehab(gambler, arguments.TryGetValue("confirm", out _));
    }
}

[KasinoCommand] public class ShopDrugsCommand : ICommand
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
        new Regex(@"^call derrick (?<confirm>confirm)$", RegexOptions.IgnoreCase),
        new Regex(@"^call derrick$", RegexOptions.IgnoreCase),
        new Regex(@"^buy drugs$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "buy drugs";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        if (arguments.TryGetValue("confirm", out _))
        {
            await botInstance.BotServices.KasinoShop.ProcessRelapse(gambler);
            return;
        }
        int drug;
        decimal amount;
        if (arguments.TryGetValue("num", out var num))
        {
            drug = Convert.ToInt32(num.Value);
            if (drug == 1)
            {
                amount = botInstance.BotServices.KasinoShop.GetCurrentCrackPrice(gambler);
                await botInstance.BotServices.KasinoShop.ProcessDrugUse(gambler, amount, drug);
            }
            else
            {
                if (!arguments.TryGetValue("amount", out var amountt))
                {
                    await botInstance.SendChatMessageAsync(
                        $"{user.FormatUsername()}, you must specify how much drug you want to buy. !smoke <weed/nugs> <amount> !shop drugs <2/3> <amount>", autoDeleteAfter: cleanupDelay);
                    return;
                }
                amount = Convert.ToDecimal(amountt.Value);
                await botInstance.BotServices.KasinoShop.ProcessDrugUse(gambler, amount, drug);
                
            }
        }
        else if (arguments.TryGetValue("choice", out var choice))
        {
            string ch = choice.Value.ToLower();
            if (!arguments.TryGetValue("amount", out var amountArg))
            {
                //if they didn't put an amount they must be trying to smoke crack
                if (ch != "crack")
                {
                    await botInstance.SendChatMessageAsync(
                        $"{user.FormatUsername()}, you must specify how much drug you want to buy. !smoke <weed/nugs> <amount> !shop drugs <2/3> <amount>", autoDeleteAfter: cleanupDelay);
                    return;
                }

                amount = botInstance.BotServices.KasinoShop.GetCurrentCrackPrice(gambler);
                drug = 1;
            }
            else if (ch == "crack")
            {
                amount = botInstance.BotServices.KasinoShop.GetCurrentCrackPrice(gambler);
                drug = 1;
            }
            else if (ch == "weed")
            {
                amount = Convert.ToDecimal(amountArg.Value);
                drug = 2;
            }
            else //nugs or floor nugs
            {
                amount = (int)Convert.ToDecimal(amountArg.Value);
                drug = 3;
            }

            if (amount < 1)
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, you have to spend money to buy drugs.", autoDeleteAfter: cleanupDelay);
                return;
            }
            await botInstance.BotServices.KasinoShop.ProcessDrugUse(gambler, amount, drug);
        }
        else
        {
            await botInstance.BotServices.KasinoShop.PrintDrugMarket(gambler);
        }
    }
}

[KasinoCommand] public class ShopCarCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^buy car (?<choice>civic|type r|type-r|bentley|BMW|Audi)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop car (?<choice>civic|type r|type-r|bentley|BMW|Audi)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop car (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^buy car (?<num>\d+)$", RegexOptions.IgnoreCase),
        new Regex(@"^shop car$", RegexOptions.IgnoreCase),
        new Regex(@"^buy car$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "!shop to get a list of shop commands";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    { //civic audi bentley bmw
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        int car;
        if (arguments.TryGetValue("num", out var num))
        {
            car = Convert.ToInt32(num.Value);
            if (car < 1 || car > 4)
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid car choice, must pick 1, 2, 3, or 4 (civic, audi, bentley, bmw)", autoDeleteAfter: cleanupDelay);
                return;
            }
            await botInstance.BotServices.KasinoShop.ProcessCarPurchase(gambler, car);
        }
        else if (arguments.TryGetValue("choice", out var choice))
        {
            string carChoice = choice.Value.ToLower();
            if (carChoice == "bmw") car = 4;
            else if (carChoice == "audi") car = 2;
            else if (carChoice == "bentley") car = 3;
            else if (carChoice == "civic" || carChoice.Contains("r")) car = 1;
            else
            {
                await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, invalid car choice, must pick 1, 2, 3, or 4 (civic, audi, bentley, bmw)", autoDeleteAfter: cleanupDelay);
                return;
            }
            await botInstance.BotServices.KasinoShop.ProcessCarPurchase(gambler, car);
        }
        else
        {
            string str = "";
            for (int i = 1; i <= KasinoShop.DefaultCars.Count; i++)
            {
                str += $"{i}: {KasinoShop.DefaultCars.ElementAt(i - 1).Value}[br]";
            }
            await botInstance.SendChatMessageAsync(str, autoDeleteAfter: cleanupDelay);
        }
    }
}


[KasinoCommand] public class ShopDepositCommand : ICommand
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
    public string? HelpText => "!shop to get a list of shop commands";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(5)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        if (!arguments.TryGetValue("amount", out var amount))
        {
            await botInstance.BotServices.KasinoShop.PrintBalance(gambler);
            return;
        }
        decimal depo = Convert.ToDecimal(amount!.Value);
        await botInstance.BotServices.KasinoShop.ProcessDeposit(gambler, depo);
    }
}

[KasinoCommand] public class ShopCarJobCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^work job$", RegexOptions.IgnoreCase),
        new Regex(@"^shop job$", RegexOptions.IgnoreCase),
        new Regex(@"^shop work$", RegexOptions.IgnoreCase),
        new Regex(@"^work$", RegexOptions.IgnoreCase),
        new Regex(@"^job$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "work a job if you have a car";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30); //if you total your car it happens when you "get home from work", you can only work every 6 hours
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);

        await botInstance.BotServices.KasinoShop.ProcessWorkJob(gambler);
    }
}

[KasinoCommand] public class ShopWithdrawCommand : ICommand
{
    public List<Regex> Patterns =>
    [
        new Regex(@"^withdraw (?<amount>\d+(?:\.\d+)?)$", RegexOptions.IgnoreCase),
        new Regex(@"^withdraw$", RegexOptions.IgnoreCase)
    ];
    public string? HelpText => "withdraw from kasino to shop";
    public UserRight RequiredRight => UserRight.Loser;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 1,
        Window = TimeSpan.FromSeconds(5)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        var gambler = await Money.GetGamblerEntityAsync(user.Id, ct: ctx);
        if (gambler == null)
        {
            throw new InvalidOperationException($"Caught a null when retrieving gambler for {user.KfUsername}");
        }
        await GlobalShopFunctions.CheckProfile(botInstance, user, gambler);
        if (!arguments.TryGetValue("amount", out var amount))
        {
            string wagerLock = "";
            if (!botInstance.BotServices.KasinoShop.CheckWagerReq(gambler))
            {
                wagerLock +=
                    $", and you need to finish your wager requirement before you can withdraw. {await botInstance.BotServices.KasinoShop.RemainingWagerReq(gambler).FormatKasinoCurrencyAsync()} remaining to be wagered before you can withdraw.";
            }
            await botInstance.SendChatMessageAsync(
                $"{user.FormatUsername()}, you can withdraw from your kasino balance of {await gambler.Balance.FormatKasinoCurrencyAsync()}. You must withdraw a minimum of {await 5000m.FormatKasinoCurrencyAsync()}{wagerLock}.", autoDeleteAfter: cleanupDelay);
            return;
        }
        decimal withdraw = Convert.ToDecimal(amount!.Value);
        if (withdraw < 5000)
        {
            await botInstance.SendChatMessageAsync($"{user.FormatUsername()}, you must withdraw a minimum of {await 5000m.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await botInstance.BotServices.KasinoShop.ProcessWithdraw(gambler, withdraw);
    }
}

/// <summary>
/// RIGGING
/// </summary>
//--------------------------------------------------

[KasinoCommand] public class FlipSwitchCommand : ICommand
{
    private Rigging type = Rigging.Switch;

    public List<Regex> Patterns =>
    [
        new Regex(@"^flip switch")
    ];
    public string? HelpText => "flips a switch";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }

        await botInstance.BotServices.KasinoShop!.ProcessRigging(type);
    }
}

[KasinoCommand] public class PushButtonCommand : ICommand
{
    private Rigging type = Rigging.Button;
    public List<Regex> Patterns =>
    [
        new Regex(@"^push button")
    ];
    public string? HelpText => "flips a switch";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }

        await botInstance.BotServices.KasinoShop!.ProcessRigging(type);
    }
}

[KasinoCommand] public class PullLeverCommand : ICommand
{
    private Rigging type = Rigging.Lever;
    public List<Regex> Patterns =>
    [
        new Regex(@"^pull lever")
    ];
    public string? HelpText => "flips a switch";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromMinutes(6); //needs 5 minutes for the lever to return to its original position
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        await botInstance.BotServices.KasinoShop!.ProcessRigging(type);
    }
}

[KasinoCommand] public class DialCommand : ICommand
{
    private Rigging type = Rigging.Dial;
    public List<Regex> Patterns =>
    [
        new Regex(@"^dial (?<choice>up|down)")
    ];
    public string? HelpText => "flips a switch";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        if (!arguments.TryGetValue("choice", out var choice)) return;
        bool dialUp = choice.Value.ToLower() == "up";
        await botInstance.BotServices.KasinoShop!.ProcessRigging(type, dial: dialUp);
    }
}

[KasinoCommand] public class KeypadCommand : ICommand
{
    private Rigging type = Rigging.Keypad;
    public List<Regex> Patterns =>
    [
        new Regex(@"^keypad (?<num>\d+(?:\.\d+)?)")
    ];
    public string? HelpText => "flips a switch";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }

        if (!arguments.TryGetValue("num", out var num)) return;
        var number = Convert.ToDecimal(num.Value);
        
        await botInstance.BotServices.KasinoShop!.ProcessRigging(type, number);
    }
}

[KasinoCommand] public class PanelCommand : ICommand
{
    private Rigging type = Rigging.Dial;
    public List<Regex> Patterns =>
    [
        new Regex(@"^panel")
    ];
    public string? HelpText => "flips a switch";
    public UserRight RequiredRight => UserRight.TrueAndHonest;
    public TimeSpan Timeout => TimeSpan.FromSeconds(30);
    public RateLimitOptionsModel? RateLimitOptions => new RateLimitOptionsModel
    {
        MaxInvocations = 2,
        Window = TimeSpan.FromSeconds(60)
    };

    public async Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments,
        CancellationToken ctx)
    {
        var cleanupDelay = TimeSpan.FromSeconds(10);
        if (botInstance.BotServices.KasinoShop == null)
        {
            await botInstance.SendChatMessageAsync("KasinoShop is not currently running.", autoDeleteAfter: cleanupDelay);
            return;
        }
        
        await botInstance.BotServices.KasinoShop!.GetCurrentRiggingState();
    }
}








public static class GlobalShopFunctions
{
    public static async Task CheckProfile(ChatBot botInstance, UserDbModel user, GamblerDbModel gambler) //checks if the user trying to run the command has a profile. if they do not, creates a profile for them
    {
        if (!botInstance.BotServices.KasinoShop!.Gambler_Profiles.ContainsKey(user.KfId))
        {
            await botInstance.BotServices.KasinoShop.CreateProfile(gambler);
            await botInstance.SendChatMessageAsync($"Created kasino shop profile for {user.FormatUsername()}({user.KfId})");
        }
        
    }
}
