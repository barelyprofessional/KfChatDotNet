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

        var shouldSmash = false;
        string? levelUpMessage = null;
        var wagerRequirementComplete = false;
        (string Text, string? DmText)? psychosisAnnouncement = null;
        KasinoShopProfileDbModel? whisperProfile = null;
        DateTimeOffset whisperNow = default;
        int kfId = 0;

        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true);
            kfId = profile.User.KfId;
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
                    wagerRequirementComplete = true;
                }
            }

            var sendWhisper = false;
            if (IsPsychotic(sd, psychosisClearDays, now))
            {
                var flipped = await RollPsychosisAsync(profile, profile.Assets, skinBuffs, wager, psychosisClearDays, now, ct);
                var calm = (IsWeeded(sd, now) ? weedCalm : 1.0) * Math.Max(0.0, 1.0 - (double)GetSkinBonus(profile, profile.Assets, SkinBuff.Calm, skinBuffs));
                var quoteChance = flipped ? flipQuoteChance : netEffect < 0 ? lossQuoteChance : 0.0;

                if (Money.GetRandomDouble(gambler) < quoteChance * calm)
                {
                    psychosisAnnouncement = await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, now, sendImmediately: false, ct);
                }
                else
                {
                    sendWhisper = true;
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

            if (sendWhisper)
            {
                whisperProfile = profile;
                whisperNow = now;
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        if (whisperProfile != null)
        {
            await SendWhisperAsync(whisperProfile, netEffect, whisperNow, ct);
        }

        if (levelUpMessage != null)
        {
            await SendChatAsync(levelUpMessage, autoDeleteAfter: TimeSpan.FromSeconds(10));
        }

        if (wagerRequirementComplete)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, wager requirement complete.", autoDeleteAfter: TimeSpan.FromSeconds(5));
        }

        if (psychosisAnnouncement != null)
        {
            await SendRoomAsync(psychosisAnnouncement.Value.Text, autoDeleteAfter: TimeSpan.FromSeconds(10));
            if (!string.IsNullOrEmpty(psychosisAnnouncement.Value.DmText))
            {
                _ = SendPrivatelyAsync(kfId, psychosisAnnouncement.Value.DmText, ct);
            }
        }

        if (shouldSmash)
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

        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();

            var recipientProfile = await LoadOrCreateProfileAsync(db, recipient, ct);
            recipientProfile.StateData.StatTracker.TotalDeposited += amount;

            var senderProfile = await LoadOrCreateProfileAsync(db, sender, ct);
            senderProfile.StateData.StatTracker.TotalWithdrawn += amount;
            senderProfile.StateData.KreditScore += amount * juicerKreditRatio;

            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _dbWriteLock.Release();
        }
    }

    public async Task RecordLossbackAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
            profile.StateData.StatTracker.TotalLossback += amount;
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _dbWriteLock.Release();
        }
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
