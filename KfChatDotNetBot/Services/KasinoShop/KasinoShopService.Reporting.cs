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

        Dictionary<string, SkinBuffSettingEntry>? skinBuffs = null;
        if (profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
        {
            var sponsorSettings = await SettingsProvider.GetMultipleValuesAsync([
                BuiltIn.Keys.KasinoShopSponsorLevels,
                BuiltIn.Keys.KasinoShopSkinBuffs
            ]);
            var sponsorLevels = sponsorSettings[BuiltIn.Keys.KasinoShopSponsorLevels].JsonDeserialize<List<SponsorLevelSettingEntry>>() ?? [];
            skinBuffs = sponsorSettings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

            var oldLevel = GetSponsorLevel(sd.SponsorXp, sponsorLevels);
            var xpBonus = GetSkinBonus(profile, profile.Assets, SkinBuff.SponsorXp, skinBuffs);
            sd.SponsorXp += wager * (1m + xpBonus);
            var newLevel = GetSponsorLevel(sd.SponsorXp, sponsorLevels);
            if (newLevel > oldLevel)
            {
                var bonus = GetSponsorBonus(sd.SponsorXp, sponsorLevels);
                await SendChatAsync(
                    $"{gambler.User.FormatUsername()}, you reached sponsor level {newLevel}! Your daily sponsor bonus is now {await bonus.FormatKasinoCurrencyAsync()}.",
                    autoDeleteAfter: TimeSpan.FromSeconds(10));
            }
        }

        var required = sd.SponsorWagerRequirement ?? 0m;
        if (required > 0m)
        {
            var wagered = (sd.SponsorWagerAmount ?? 0m) + wager;
            sd.SponsorWagerAmount = wagered;
            var finished = wagered >= required;
            if (finished || newBalance < 1m)
            {
                sd.SponsorWagerAmount = 0m;
                sd.SponsorWagerRequirement = 0m;
            }
            if (finished)
            {
                await SendChatAsync($"{gambler.User.FormatUsername()}, wager requirement complete.", autoDeleteAfter: TimeSpan.FromSeconds(5));
            }
        }

        var psychosisClearDays = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopPsychosisClearDays)).ToType<double>();
        var shouldSmash = false;
        if (IsPsychotic(sd, psychosisClearDays, now))
        {
            var psySettings = await SettingsProvider.GetMultipleValuesAsync([
                BuiltIn.Keys.KasinoShopWeedCalm,
                BuiltIn.Keys.KasinoShopPsychosisFlipQuoteChance,
                BuiltIn.Keys.KasinoShopPsychosisLossQuoteChance,
                BuiltIn.Keys.KasinoShopPsychosisBigLossSmashChance,
                BuiltIn.Keys.KasinoShopPsychosisSmashChance
            ]);
            skinBuffs ??= (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopSkinBuffs)).JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

            var weedCalm = psySettings[BuiltIn.Keys.KasinoShopWeedCalm].ToType<double>();
            var flipQuoteChance = psySettings[BuiltIn.Keys.KasinoShopPsychosisFlipQuoteChance].ToType<double>();
            var lossQuoteChance = psySettings[BuiltIn.Keys.KasinoShopPsychosisLossQuoteChance].ToType<double>();
            var bigLossSmashChance = psySettings[BuiltIn.Keys.KasinoShopPsychosisBigLossSmashChance].ToType<double>();
            var smashChanceBase = psySettings[BuiltIn.Keys.KasinoShopPsychosisSmashChance].ToType<double>();

            var flipped = await RollPsychosisAsync(profile, profile.Assets, skinBuffs, wager, psychosisClearDays, now, ct);
            var calm = (IsWeeded(sd, now) ? weedCalm : 1.0) * (1.0 - (double)GetSkinBonus(profile, profile.Assets, SkinBuff.Calm, skinBuffs));
            var quoteChance = flipped ? flipQuoteChance : netEffect < 0 ? lossQuoteChance : 0.0;

            if (Money.GetRandomDouble(gambler) < quoteChance * calm)
            {
                await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, now, ct);
            }
            else
            {
                await SendWhisperAsync(profile, netEffect, now, ct);
            }

            if (netEffect < 0 && CanSmash(profile.Assets))
            {
                var smashChance = wager > newBalance / 10m
                    ? bigLossSmashChance * calm
                    : smashChanceBase * calm;
                if (Money.GetRandomDouble(gambler) <= smashChance)
                {
                    shouldSmash = true;
                }
            }
        }

        SyncProfileStateFlags(profile, psychosisClearDays, now);
        await db.SaveChangesAsync(ct);

        if (shouldSmash)
        {
            await ProcessSmashAsync(gambler, ct);
        }
    }

    public async Task RecordTransferAsync(GamblerDbModel sender, GamblerDbModel recipient, decimal amount, CancellationToken ct = default)
    {
        var juicerKreditRatio = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopJuicerKreditRatio)).ToType<decimal>();

        await using var db = new ApplicationDbContext();

        var recipientProfile = await LoadOrCreateProfileAsync(db, recipient, ct);
        recipientProfile.StateData.StatTracker.TotalDeposited += amount;

        var senderProfile = sender.User.Id == recipient.User.Id
            ? recipientProfile
            : await LoadOrCreateProfileAsync(db, sender, ct);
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
