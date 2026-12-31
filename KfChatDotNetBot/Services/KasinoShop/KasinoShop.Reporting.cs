using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services;

public partial class KasinoShop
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
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true);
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
            var oldLevel = GetSponsorLevel(sd.SponsorXp, settings);
            var xpBonus = GetSkinBonus(profile, profile.Assets, SkinBuff.SponsorXp, settings);
            sd.SponsorXp += wager * (1m + xpBonus);
            var newLevel = GetSponsorLevel(sd.SponsorXp, settings);
            if (newLevel > oldLevel)
            {
                var bonus = GetSponsorBonus(sd.SponsorXp, settings);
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

        var shouldSmash = false;
        if (IsPsychotic(sd, settings, now))
        {
            var flipped = RollPsychosis(profile, profile.Assets, settings, wager, now);
            var calm = (IsWeeded(sd, now) ? settings.WeedCalm : 1.0) * (1.0 - (double)GetSkinBonus(profile, profile.Assets, SkinBuff.Calm, settings));
            var quoteChance = flipped ? settings.PsychosisFlipQuoteChance : netEffect < 0 ? settings.PsychosisLossQuoteChance : 0.0;

            if (Money.GetRandomDouble(gambler) < quoteChance * calm)
            {
                await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, settings, now, ct);
            }
            else
            {
                QueuePsychosisWhisper(profile, settings, netEffect, now);
            }

            if (netEffect < 0 && CanSmash(profile.Assets))
            {
                var smashChance = wager > newBalance / 10m
                    ? settings.PsychosisBigLossSmashChance * calm
                    : settings.PsychosisSmashChance * calm;
                if (Money.GetRandomDouble(gambler) <= smashChance)
                {
                    shouldSmash = true;
                }
            }
        }

        SyncProfileStateFlags(profile, settings, now);
        await db.SaveChangesAsync(ct);

        if (shouldSmash)
        {
            await ProcessSmashAsync(gambler, ct);
        }
    }

    public async Task RecordTransferAsync(GamblerDbModel sender, GamblerDbModel recipient, decimal amount, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);

        var recipientProfile = await db.KasinoShopProfiles.FirstOrDefaultAsync(p => p.UserId == recipient.User.Id, ct);
        if (recipientProfile != null)
        {
            recipientProfile.StateData.StatTracker.TotalDeposited += amount;
        }

        var senderProfile = await db.KasinoShopProfiles.FirstOrDefaultAsync(p => p.UserId == sender.User.Id, ct);
        if (senderProfile != null)
        {
            senderProfile.StateData.StatTracker.TotalWithdrawn += amount;
            senderProfile.StateData.KreditScore += amount * settings.JuicerKreditRatio;
        }

        if (recipientProfile != null || senderProfile != null)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task RecordLossbackAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        profile.StateData.StatTracker.TotalLossback += amount;
        await db.SaveChangesAsync(ct);
    }

    public async Task PrintRtpAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);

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
