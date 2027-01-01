using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Settings;

namespace KfChatDotNetBot.Services.KasinoShop;

public partial class KasinoShopService
{
    public async Task RecordWagerAsync(
        GamblerDbModel gambler,
        WagerGame game,
        decimal wager,
        decimal netEffect,
        decimal newBalance,
        CancellationToken ct = default)
    {
        var sponsorSettings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopSponsorLevels,
            BuiltIn.Keys.KasinoShopSkinBuffs,
            BuiltIn.Keys.KasinoShopPsychosisClearDays,
            BuiltIn.Keys.KasinoShopWeedCalm,
            BuiltIn.Keys.KasinoShopPsychosisFlipQuoteChance,
            BuiltIn.Keys.KasinoShopPsychosisLossQuoteChance,
            BuiltIn.Keys.KasinoShopPsychosisBigLossSmashChance,
            BuiltIn.Keys.KasinoShopPsychosisSmashChance
        ]);
        var sponsorLevels = sponsorSettings[BuiltIn.Keys.KasinoShopSponsorLevels].JsonDeserialize<List<SponsorLevelSettingEntry>>() ?? [];
        var skinBuffs = sponsorSettings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();
        var psychosisClearDays = sponsorSettings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();
        var weedCalm = sponsorSettings[BuiltIn.Keys.KasinoShopWeedCalm].ToType<double>();
        var flipQuoteChance = sponsorSettings[BuiltIn.Keys.KasinoShopPsychosisFlipQuoteChance].ToType<double>();
        var lossQuoteChance = sponsorSettings[BuiltIn.Keys.KasinoShopPsychosisLossQuoteChance].ToType<double>();
        var bigLossSmashChance = sponsorSettings[BuiltIn.Keys.KasinoShopPsychosisBigLossSmashChance].ToType<double>();
        var smashChanceBase = sponsorSettings[BuiltIn.Keys.KasinoShopPsychosisSmashChance].ToType<double>();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true);
        var now = DateTimeOffset.UtcNow;
        var sd = profile.StateData;

        var stat = sd.StatTracker.GameStats.FirstOrDefault(g => g.Game == game);
        if (stat == null)
        {
            stat = new KasinoShopGameWagerStatModel { Game = game };
            sd.StatTracker.GameStats.Add(stat);
        }
        stat.TotalWagered += wager;
        stat.NetProfit += netEffect;

        string? levelUpMessage = null;
        if (profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
        {
            var oldLevel = GetSponsorLevel(sd.SponsorXp, sponsorLevels);
            var xpBonus = GetSkinBonus(profile, profile.Assets, SkinBuff.SponsorXp, skinBuffs);
            sd.SponsorXp += wager * (1m + xpBonus);
            var newLevel = GetSponsorLevel(sd.SponsorXp, sponsorLevels);
            if (newLevel > oldLevel)
            {
                var bonus = GetSponsorBonus(sd.SponsorXp, sponsorLevels);
                levelUpMessage = $"{gambler.User.FormatUsername()}, you reached sponsor level {newLevel}! Your daily sponsor bonus is now {await bonus.FormatKasinoCurrencyAsync()}.";
            }
        }

        var wagerRequirementComplete = false;
        var required = sd.SponsorWagerRequirement ?? 0m;
        if (required > 0m)
        {
            var wagered = (sd.SponsorWagerAmount ?? 0m) + wager;
            sd.SponsorWagerAmount = wagered;
            wagerRequirementComplete = wagered >= required;
            if (wagerRequirementComplete || newBalance < 1m)
            {
                sd.SponsorWagerAmount = 0m;
                sd.SponsorWagerRequirement = 0m;
            }
        }

        var psychotic = IsPsychotic(sd, psychosisClearDays, now);
        var flipped = psychotic && await RollPsychosisAsync(profile, profile.Assets, skinBuffs, wager, psychosisClearDays, now, ct);

        SyncProfileStateFlags(profile, psychosisClearDays, now);
        await db.SaveChangesAsync(ct);

        if (levelUpMessage != null)
        {
            await SendChatAsync(levelUpMessage, autoDeleteAfter: TimeSpan.FromSeconds(10));
        }

        if (wagerRequirementComplete)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, wager requirement complete.", autoDeleteAfter: TimeSpan.FromSeconds(5));
        }

        if (!psychotic)
        {
            return;
        }

        var weedMultiplier = 1.0;
        if (IsWeeded(sd, now))
        {
            weedMultiplier = weedCalm;
        }
        var calm = weedMultiplier * Math.Max(0.0, 1.0 - (double)GetSkinBonus(profile, profile.Assets, SkinBuff.Calm, skinBuffs));

        var quoteChance = 0.0;
        if (flipped)
        {
            quoteChance = flipQuoteChance;
        }
        else if (netEffect < 0)
        {
            quoteChance = lossQuoteChance;
        }

        if (Money.GetRandomDouble(gambler) < quoteChance * calm)
        {
            await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, now, ct: ct);
        }
        else
        {
            await SendWhisperAsync(profile, netEffect, now, ct);
        }

        if (netEffect >= 0 || !CanSmash(profile.Assets))
        {
            return;
        }

        double smashChance;
        if (wager > newBalance / 10m)
        {
            smashChance = bigLossSmashChance * calm;
        }
        else
        {
            smashChance = smashChanceBase * calm;
        }
        if (Money.GetRandomDouble(gambler) <= smashChance)
        {
            await ProcessSmashAsync(gambler, ct);
        }
    }

    public async Task RecordTransferAsync(GamblerDbModel sender, GamblerDbModel recipient, decimal amount, CancellationToken ct = default)
    {
        if (sender.User.Id == recipient.User.Id)
        {
            return;
        }

        var juicerKreditRatio = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopJuicerKreditRatio)).ToType<decimal>();

        await using var db = new ApplicationDbContext();

        var recipientProfile = await LoadOrCreateProfileAsync(db, recipient, ct);
        recipientProfile.StateData.StatTracker.TotalDeposited += amount;

        var senderProfile = await LoadOrCreateProfileAsync(db, sender, ct);
        senderProfile.StateData.StatTracker.TotalWithdrawn += amount;
        senderProfile.StateData.KreditScore += amount * juicerKreditRatio;

        await db.SaveChangesAsync(ct);
    }

    public async Task RecordLossbackAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
        profile.StateData.StatTracker.TotalLossback += amount;
        await db.SaveChangesAsync(ct);
    }

    public async Task PrintRtpAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct);

        var stats = profile.StateData.StatTracker.GameStats;
        var totalWagered = stats.Sum(s => s.TotalWagered);
        var totalNet = stats.Sum(s => s.NetProfit);

        if (totalWagered <= 0m)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you haven't wagered anything yet.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var globalRtp = (totalWagered + totalNet) / totalWagered * 100m;
        var lines = new List<string>
        {
            gambler.User.FormatUsername(),
            $"Global RTP: {globalRtp:N2}%"
        };

        foreach (var gameStat in stats.Where(s => s.TotalWagered > 0m))
        {
            var gameRtp = (gameStat.TotalWagered + gameStat.NetProfit) / gameStat.TotalWagered * 100m;
            lines.Add($"{gameStat.Game} RTP: {gameRtp:N2}%");
        }

        await SendChatAsync(string.Join("[br]", lines), autoDeleteAfter: TimeSpan.FromSeconds(10));
    }
}
