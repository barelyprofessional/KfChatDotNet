using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services;

public partial class KasinoShop
{
    public async Task ProcessSponsorshipAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);

        if (profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you are already sponsored.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.State |= KasinoShopProfileStateFlags.IsSponsored;
        await db.SaveChangesAsync(ct);
        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, you are now sponsored! You can claim your bonus every day with !sponsor bonus",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessSponsorshipEndAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);

        profile.State &= ~KasinoShopProfileStateFlags.IsSponsored;
        await db.SaveChangesAsync(ct);
        await SendChatAsync($"{gambler.User.FormatUsername()}, you are no longer sponsored!", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessSponsorBonusAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        if (!profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{gambler.User.FormatUsername()}, you aren't sponsored. Use !shop sponsorship first.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (profile.StateData.LastSponsorBonus.HasValue && now - profile.StateData.LastSponsorBonus.Value < TimeSpan.FromDays(1))
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{gambler.User.FormatUsername()}, you already claimed your bonus in the last 24 hours.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var bonus = GetSponsorBonus(profile.StateData.SponsorXp, settings);
        if (bonus <= 0)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{gambler.User.FormatUsername()}, no sponsor bonus is currently configured.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.StateData.StatTracker.TotalDeposited += bonus;
        profile.StateData.SponsorWagerRequirement = (profile.StateData.SponsorWagerRequirement ?? 0m) + bonus;
        profile.StateData.LastSponsorBonus = now;

        var newBalance = await ModifyGamblerBalanceInTxAsync(db, gambler.Id, bonus, TransactionSourceEventType.Sponsorship, "Daily sponsor bonus", now, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, you claimed your sponsor bonus of {await bonus.FormatKasinoCurrencyAsync()}. Balance: {await newBalance.FormatKasinoCurrencyAsync()}. {FormatSponsorProgress(profile.StateData.SponsorXp, settings)}",
            autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task<decimal> GetCurrentCrackPriceAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true);
        return CalculateCrackPrice(profile, settings, DateTimeOffset.UtcNow);
    }

    private static decimal CalculateCrackPrice(KasinoShopProfileDbModel profile, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var tolerance = GetCrackTolerance(profile.StateData, now);
        var discount = GetSkinBonus(profile, profile.Assets, SkinBuff.CrackPrice, settings);
        return settings.CrackPrice * (tolerance + 1) * (1m - discount);
    }

    public async Task PrintDrugMarketAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true);
        var now = DateTimeOffset.UtcNow;

        if (InRehab(profile.StateData, now))
        {
            await SendRelapseOfferAsync(gambler, profile, settings, now);
            return;
        }

        var crackPrice = CalculateCrackPrice(profile, settings, now);
        var lines = new List<string>
        {
            $"1. Crack: {await crackPrice.FormatKasinoCurrencyAsync()} per dose",
            $"2. Weed: {await settings.WeedPricePerHour.FormatKasinoCurrencyAsync()} per hour, up to {settings.WeedMaxHours} hours at once"
        };

        if (profile.StateData.FloorNugs > 0)
        {
            lines.Add($"3. Floor Nugs: {profile.StateData.FloorNugs}");
        }

        if (IsInWithdrawal(profile.StateData, settings, now))
        {
            var penalty = GetWithdrawalStrength(profile.StateData, settings, now);
            var recoveredAt = GetRecoveredAt(profile.StateData, settings, now);
            lines.Add($"You're in withdrawal, -{penalty * 100:0.#}% win rate. Smoke again or stay clean for {FormatTimeLeft(recoveredAt)}.");
        }

        await SendChatAsync($"{gambler.User.FormatUsername()} drugs for sale:[br]{string.Join("[br]", lines)}", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessDrugUseAsync(GamblerDbModel gambler, int drugType, decimal? amount = null, CancellationToken ct = default)
    {
        var drugNames = new Dictionary<int, string>
        {
            [1] = "Crack",
            [2] = "Weed",
            [3] = "Floor Nugs"
        };

        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeLoans: true);
        var now = DateTimeOffset.UtcNow;
        var sd = profile.StateData;
        var name = gambler.User.FormatUsername();

        if (InRehab(sd, now))
        {
            await SendChatAsync($"{name}, you're in rehab, no drugs for another {FormatTimeLeft(sd.RehabUntil)}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (!drugNames.ContainsKey(drugType))
        {
            await SendChatAsync($"{name}, invalid drug. 1 - crack, 2 - weed, 3 - floor nugs.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var spendAmount = amount ?? drugType switch
        {
            1 => CalculateCrackPrice(profile, settings, now),
            2 => settings.WeedPricePerHour,
            3 => 1m,
            _ => 0m
        };

        if (spendAmount <= 0)
        {
            await SendChatAsync($"{name}, you have to spend money to buy drugs.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (drugType != 3)
        {
            if (profile.KryptoBalance < spendAmount)
            {
                var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
                await SendChatAsync(
                    $"{name}, you can't afford to buy {await spendAmount.FormatKasinoCurrencyAsync()} worth of {drugNames[drugType]}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
                    autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }
        }
        else
        {
            if (sd.FloorNugs <= 0)
            {
                await SendChatAsync($"{name}, you have no floor nugs.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            if (sd.FloorNugs < spendAmount)
            {
                await SendChatAsync($"{name}, you only have {sd.FloorNugs} floor nugs, so that's all you could smoke right now.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                spendAmount = sd.FloorNugs;
            }
        }

        if (drugType is 2 or 3)
        {
            var hoursLeft = IsWeeded(sd, now) ? Math.Max(0, (sd.WeedBuffEnds!.Value - now).TotalHours) : 0;
            var newHours = drugType == 2
                ? (settings.WeedPricePerHour > 0 ? (double)(spendAmount / settings.WeedPricePerHour) : 0)
                : (int)spendAmount * settings.WeedNugMinutes / 60.0;

            if (hoursLeft + newHours > settings.WeedMaxHours)
            {
                await SendChatAsync(
                    $"{name}, you can only have {settings.WeedMaxHours} hours of weed going at once. You have {FormatTime(TimeSpan.FromHours(hoursLeft))} left.",
                    autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }
        }

        if (drugType == 1 && HasSoberChip(sd, now))
        {
            LoseSoberChip(sd);
            await SendChatAsync($"{name} lost their sober chip.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        }

        if (drugType is 1 or 2)
        {
            profile.KryptoBalance -= spendAmount;
        }

        var announcePsychosis = false;
        if (drugType == 1)
        {
            var imgTag = string.IsNullOrWhiteSpace(settings.CrackImageUrl) ? "" : $"[br][img]{settings.CrackImageUrl}[/img]";
            await SendChatAsync($"Strange lights and puffs of smoke can be seen around the corner next to {name}'s vacant desk.{imgTag}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            SmokeCrack(profile, profile.Assets, settings, now);
            announcePsychosis = IsPsychotic(sd, settings, now);
        }
        else if (drugType == 2)
        {
            var buffLength = TimeSpan.FromHours(settings.WeedPricePerHour > 0 ? (double)(spendAmount / settings.WeedPricePerHour) : 0);
            var voicesNote = IsPsychotic(sd, settings, now) ? " The voices get a little quieter." : "";
            await SendChatAsync($"{name} is smoking weed.{voicesNote}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            SmokeWeed(profile, profile.Assets, settings, buffLength, now);
            if (settings.WeedNugEarnIntervalMinutes > 0 && buffLength.TotalMinutes > settings.WeedNugEarnIntervalMinutes)
            {
                sd.FloorNugs += (int)(buffLength.TotalMinutes / settings.WeedNugEarnIntervalMinutes);
            }
        }
        else
        {
            var nugCount = (int)spendAmount;
            sd.FloorNugs = Math.Max(0, sd.FloorNugs - nugCount);
            await SendChatAsync($"{name} is smoking dank floor nugs.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            SmokeWeed(profile, profile.Assets, settings, TimeSpan.FromMinutes(settings.WeedNugMinutes * nugCount), now);
        }

        SyncProfileStateFlags(profile, settings, now);
        if (announcePsychosis)
        {
            await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, settings, now, ct);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task ProcessRehabAsync(GamblerDbModel gambler, bool confirm, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;
        var sd = profile.StateData;
        var name = gambler.User.FormatUsername();

        if (InRehab(sd, now))
        {
            await SendChatAsync($"{name}, you have {FormatTimeLeft(sd.RehabUntil)} of rehab left.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var tolerance = GetCrackTolerance(sd, now);
        var psychotic = IsPsychotic(sd, settings, now);
        if (tolerance == 0 && !psychotic)
        {
            var clean = HasSoberChip(sd, now) ? $" You've been clean for {DaysSober(sd, now)} days." : "";
            await SendChatAsync($"{name}, you don't need rehab.{clean}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var netWorth = await CalculateNetWorthAsync(db, profile, gambler.Balance, settings, now, ct);
        var discount = GetSkinBonus(profile, profile.Assets, SkinBuff.RehabPrice, settings);
        var price = Math.Max(settings.MinRehabPrice, Math.Round(netWorth * settings.RehabNetWorthPercent * (1m - discount), 2));
        var rehabLength = GetRehabLength(sd, settings, now);
        var lengthText = FormatTime(rehabLength);

        if (!confirm)
        {
            await db.SaveChangesAsync(ct);
            var psychosisText = psychotic ? " and your psychosis" : "";
            var apology = profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored) && sd.SponsorXpLost > 0
                ? $" We will give back {sd.SponsorXpLost * settings.ApologyTourXpShare:N0} XP upon completion of rehab."
                : "";
            await SendChatAsync(
                $"{name}, you need {lengthText} of rehab for {await price.FormatKasinoCurrencyAsync()}. No drugs until it's over. Finishing it clears your tolerance of {tolerance}{psychosisText}. {apology} Quitting on your own would take {FormatTimeLeft(GetRecoveredAt(sd, settings, now))}. !shop rehab confirm to check in.",
                autoDeleteAfter: TimeSpan.FromSeconds(20));
            return;
        }

        if (profile.KryptoBalance < price)
        {
            await db.SaveChangesAsync(ct);
            var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
            await SendChatAsync(
                $"{name}, you don't have enough krypto for rehab, it costs {await price.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.KryptoBalance -= price;
        EnterRehab(sd, settings, now);
        SyncProfileStateFlags(profile, settings, now);
        await db.SaveChangesAsync(ct);

        await SendChatAsync($"{name} checked into rehab for {lengthText}. It cost {await price.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task<decimal> GetRelapsePriceAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true);
        return CalculateRelapsePrice(profile, settings, DateTimeOffset.UtcNow);
    }

    private static decimal CalculateRelapsePrice(KasinoShopProfileDbModel profile, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var crackPrice = CalculateCrackPrice(profile, settings, now);
        var discount = GetSkinBonus(profile, profile.Assets, SkinBuff.RelapsePrice, settings);
        return crackPrice * settings.RelapsePriceMultiplier * (1m - discount);
    }

    private async Task SendRelapseOfferAsync(GamblerDbModel gambler, KasinoShopProfileDbModel profile, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var offer = settings.AllowRelapse
            ? $" Mr. Christmas will meet you out back for {await CalculateRelapsePrice(profile, settings, now).FormatKasinoCurrencyAsync()}, but you'll get kicked out. !call derrick confirm"
            : "";
        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, you're in rehab for another {FormatTimeLeft(profile.StateData.RehabUntil)}.{offer}",
            autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessRelapseAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeLoans: true);
        var now = DateTimeOffset.UtcNow;

        if (!InRehab(profile.StateData, now) || !settings.AllowRelapse)
        {
            await PrintDrugMarketAsync(gambler, ct);
            return;
        }

        var price = CalculateRelapsePrice(profile, settings, now);
        if (profile.KryptoBalance < price)
        {
            var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, Mr. Christmas wants {await price.FormatKasinoCurrencyAsync()} up front. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.KryptoBalance -= price;
        profile.StateData.RehabUntil = null;
        SmokeCrack(profile, profile.Assets, settings, now);
        SyncProfileStateFlags(profile, settings, now);

        await SendChatAsync(
            $"{gambler.User.FormatUsername()} got kicked out of rehab after being caught in the alley with Mr. Christmas.",
            autoDeleteAfter: TimeSpan.FromSeconds(10));

        if (IsPsychotic(profile.StateData, settings, now))
        {
            await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, settings, now, ct);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task CheckPsychosisAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true);
        var now = DateTimeOffset.UtcNow;

        if (IsPsychotic(profile.StateData, settings, now))
        {
            await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, settings, now, ct);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you are not psychotic.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        }
    }

    private static bool SmokeCrack(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        ShopSettingsSnapshot settings,
        DateTimeOffset now)
    {
        var sd = profile.StateData;
        var stacking = IsCracked(sd, now);
        var wasPsychotic = IsPsychotic(sd, settings, now);

        if (!wasPsychotic) sd.PsychosisSince = null;
        sd.SavedTolerance = GetCrackTolerance(sd, now) + 1;
        sd.CrackCounter++;
        sd.CrackHighDoses = stacking ? sd.CrackHighDoses + 1 : 1;
        sd.CrackBuffEnds = (stacking ? sd.CrackBuffEnds!.Value : now) + TimeSpan.FromMinutes(settings.CrackDurationMinutes);
        sd.LastSmokedCrack = now;

        if (wasPsychotic) return false;
        if (Random.Shared.NextDouble() >= (sd.SavedTolerance - settings.PsychosisSafeTolerance) * settings.PsychosisChancePerDose)
            return false;

        sd.PsychosisSince = now;
        sd.PsychosisFlips = 0;
        sd.PsychosisUsualBet = 0m;
        sd.PsychosisBaited = false;
        StartPsychosisStreak(profile, assets, settings, high: false);
        return true;
    }

    private static void SmokeWeed(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        ShopSettingsSnapshot settings,
        TimeSpan buffLength,
        DateTimeOffset now)
    {
        var sd = profile.StateData;
        var bonus = (double)GetSkinBonus(profile, assets, SkinBuff.WeedLength, settings);
        var start = IsWeeded(sd, now) ? sd.WeedBuffEnds!.Value : now;
        sd.WeedBuffEnds = start + buffLength * (1.0 + bonus);
    }

    private static void EnterRehab(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var length = GetRehabLength(sd, settings, now);
        sd.RehabUntil = now + length;
        sd.RehabStarted = now;
        sd.CrackHighDoses = 0;
        sd.CrackBuffEnds = null;
        sd.PsychosisSince = null;
        sd.WeedBuffEnds = null;
    }

    private static void LoseSoberChip(KasinoShopProfileStateDataModel sd)
    {
        sd.SavedTolerance = 0;
        sd.PsychosisSince = null;
        sd.RehabUntil = null;
    }

    private static bool RollPsychosis(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        ShopSettingsSnapshot settings,
        decimal wager,
        DateTimeOffset now)
    {
        var sd = profile.StateData;
        if (!IsPsychotic(sd, settings, now)) return false;

        var flipped = false;
        if (!sd.PsychosisHigh)
        {
            sd.PsychosisTinyBets = wager <= sd.PsychosisUsualBet * settings.PsychosisTinyBetRatio ? sd.PsychosisTinyBets + 1 : 0;
            sd.PsychosisUsualBet += (wager - sd.PsychosisUsualBet) * settings.PsychosisUsualBetSpeed;
        }

        sd.PsychosisStreakLeft--;
        var flipChance = sd.PsychosisHigh ? settings.PsychosisHighFlipChance : GetPsychosisLowFlipChance(sd, settings, now);
        if (sd.PsychosisStreakLeft <= 0 && Random.Shared.NextDouble() < flipChance)
        {
            sd.PsychosisFlips++;
            StartPsychosisStreak(profile, assets, settings, !sd.PsychosisHigh);
            flipped = true;
        }

        sd.PsychosisPatience = (decimal)(settings.PsychosisMinPatience + Random.Shared.NextDouble() * (settings.PsychosisMaxPatience - settings.PsychosisMinPatience));
        sd.PsychosisBaited = Random.Shared.NextDouble() < Math.Min(settings.PsychosisMaxBait, sd.PsychosisTinyBets * settings.PsychosisBaitPerBet);
        return flipped;
    }

    private static void StartPsychosisStreak(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        ShopSettingsSnapshot settings,
        bool high)
    {
        var sd = profile.StateData;
        sd.PsychosisHigh = high;
        sd.PsychosisStreakLeft = high
            ? Random.Shared.Next(3, 6) + (int)GetSkinBonus(profile, assets, SkinBuff.HighStreak, settings)
            : Random.Shared.Next(3, 11);
        sd.PsychosisTinyBets = 0;
    }

    private async Task AnnouncePsychosisAsync(
        ApplicationDbContext db,
        KasinoShopProfileDbModel profile,
        string rawUsername,
        ShopSettingsSnapshot settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (settings.PsychosisSayings.Count == 0) return;

        var formatted = profile.User.FormatUsername();
        var assetQuote = GetMostExpensiveAsset(profile.Assets)?.Name ?? "Yeezys";
        var template = settings.PsychosisSayings[Random.Shared.Next(settings.PsychosisSayings.Count)];
        var text = template
            .Replace("{name}", rawUsername)
            .Replace("{nameUpper}", rawUsername.ToUpperInvariant())
            .Replace("{formatted}", formatted)
            .Replace("{assetQuote}", assetQuote);

        await SendRoomAsync(text, autoDeleteAfter: TimeSpan.FromSeconds(10));
        profile.StateData.LastPsychosisAnnounced = now;
        await BadPressAsync(profile, settings, now);
        SyncProfileStateFlags(profile, settings, now);
        ct.ThrowIfCancellationRequested();
        _ = db;
    }

    private Task BadPressAsync(KasinoShopProfileDbModel profile, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var sd = profile.StateData;
        if (sd.SponsorXp <= 0) return Task.CompletedTask;
        if (sd.LastBadPress.HasValue && now - sd.LastBadPress.Value < TimeSpan.FromHours(settings.BadPressCooldownHours))
            return Task.CompletedTask;

        sd.LastBadPress = now;
        var oldLevel = GetSponsorLevel(sd.SponsorXp, settings);
        var discount = GetSkinBonus(profile, profile.Assets, SkinBuff.BadPress, settings);
        var lost = sd.SponsorXp * settings.BadPressXpLoss * (1m - discount);
        sd.SponsorXp -= lost;
        sd.SponsorXpLost += lost;

        if (!profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
            return Task.CompletedTask;

        var newLevel = GetSponsorLevel(sd.SponsorXp, settings);
        var dropped = newLevel < oldLevel ? $" You got dropped to sponsor level {newLevel}." : "";
        _ = SendPrivatelyAsync(profile.User.KfId, $"We saw that. For this transgression, you lost {lost:N0} sponsor XP.{dropped}");
        return Task.CompletedTask;
    }

    private async Task<bool> ApologyTourAsync(KasinoShopProfileDbModel profile, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var sd = profile.StateData;
        if (!HasSoberChip(sd, now) || !profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored) || sd.SponsorXpLost <= 0)
            return false;

        var oldLevel = GetSponsorLevel(sd.SponsorXp, settings);
        var forgiven = sd.SponsorXpLost * settings.ApologyTourXpShare;
        sd.SponsorXp += forgiven;
        sd.SponsorXpLost = 0m;
        var newLevel = GetSponsorLevel(sd.SponsorXp, settings);
        var back = newLevel > oldLevel ? $" They're back up to sponsor level {newLevel}." : "";
        await SendRoomAsync(
            $"{profile.User.FormatUsername()} finished rehab and is really sorry for everything they said about the Kasino. We forgave them and gave back {forgiven:N0} sponsor XP.{back}",
            autoDeleteAfter: TimeSpan.FromSeconds(30));
        return true;
    }

    private void QueuePsychosisWhisper(KasinoShopProfileDbModel profile, ShopSettingsSnapshot settings, decimal net, DateTimeOffset now)
    {
        var sd = profile.StateData;
        var depth = GetPsychosisDepth(sd, settings, now);
        var chance = settings.WhisperStartChance + (settings.WhisperDeepChance - settings.WhisperStartChance) * depth;
        if (IsWeeded(sd, now)) chance *= settings.WeedCalm;
        chance *= 1.0 - (double)GetSkinBonus(profile, profile.Assets, SkinBuff.Calm, settings);

        if (Random.Shared.NextDouble() >= chance) return;

        var roll = Random.Shared.NextDouble();
        List<WhisperSettingEntry> pool;
        if (depth >= 1.0 && roll < settings.WhisperDarkest && settings.DarkestWhispers.Count > 0)
        {
            pool = settings.DarkestWhispers;
        }
        else if (roll < settings.WhisperStartSinister + (settings.WhisperDeepSinister - settings.WhisperStartSinister) * depth && settings.SinisterWhispers.Count > 0)
        {
            pool = settings.SinisterWhispers;
        }
        else
        {
            pool = settings.NextBetWhispers;
        }

        bool? won = net > 0 ? true : net < 0 ? false : null;
        var fitting = pool.Where(w => w.OnWin == null || w.OnWin == won).ToList();
        if (fitting.Count == 0) return;

        _ = SendPrivatelyAsync(profile.User.KfId, fitting[Random.Shared.Next(fitting.Count)].Text);
    }
}
