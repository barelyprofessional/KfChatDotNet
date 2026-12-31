using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services;

public partial class KasinoShop
{
    public async Task EnsureProfileAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var exists = await db.KasinoShopProfiles.AnyAsync(p => p.UserId == gambler.User.Id, ct);
        if (exists) return;

        var settings = await LoadSettingsAsync(ct);
        await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        await db.SaveChangesAsync(ct);
        await SendChatAsync($"Creating profile for {gambler.User.FormatUsername()}...", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    private async Task<KasinoShopProfileDbModel> LoadOrCreateProfileAsync(
        ApplicationDbContext db,
        GamblerDbModel gambler,
        ShopSettingsSnapshot settings,
        CancellationToken ct,
        bool includeAssets = false,
        bool includeLoans = false,
        bool includeValueChanges = false)
    {
        IQueryable<KasinoShopProfileDbModel> query = db.KasinoShopProfiles.Include(p => p.User);

        if (includeAssets)
        {
            query = query.Include(p => p.Assets).ThenInclude(a => a.Investment);
            if (includeValueChanges)
            {
                query = query.Include(p => p.Assets).ThenInclude(a => a.ValueChangeReports);
            }
        }

        if (includeLoans)
        {
            query = query
                .Include(p => p.LoansTaken).ThenInclude(l => l.Lender).ThenInclude(lp => lp.User)
                .Include(p => p.LoansOwed).ThenInclude(l => l.Borrower).ThenInclude(bp => bp.User);
        }

        var profile = await query.FirstOrDefaultAsync(p => p.UserId == gambler.User.Id, ct);
        if (profile != null)
        {
            profile.StateData ??= new KasinoShopProfileStateDataModel();
            profile.StateData.StatTracker ??= new KasinoShopStatTrackerModel();
            profile.StateData.StatTracker.GameStats ??= new List<KasinoShopGameWagerStatModel>();
            profile.StateData.ShoeMarketOffers ??= new List<ShoeOfferModel>();
            return profile;
        }

        var now = DateTimeOffset.UtcNow;
        var offers = RollShoeOffers(gambler, settings);
        profile = new KasinoShopProfileDbModel
        {
            UserId = gambler.User.Id,
            LastGamblerId = gambler.Id,
            Difficulty = "",
            KryptoBalance = 0m,
            State = KasinoShopProfileStateFlags.None,
            StateData = new KasinoShopProfileStateDataModel
            {
                KreditScore = settings.DefaultKreditScore,
                HouseEdgeModifier = 0m,
                SponsorWagerAmount = 0m,
                SponsorWagerRequirement = 0m,
                ShoeMarketOpened = now,
                ShoeMarketOffers = offers,
                StatTracker = new KasinoShopStatTrackerModel()
            }
        };

        db.KasinoShopProfiles.Add(profile);
        await db.SaveChangesAsync(ct);

        // Attach navigation for immediate formatting inside the same context
        if (profile.User == null!)
        {
            await db.Entry(profile).Reference(p => p.User).LoadAsync(ct);
        }

        return profile;
    }

    private static bool IsLoanable(KasinoShopProfileStateDataModel sd, DateTimeOffset now)
        => sd.LoanableUntil.HasValue && now < sd.LoanableUntil.Value;

    private static bool IsCracked(KasinoShopProfileStateDataModel sd, DateTimeOffset now)
        => sd.CrackBuffEnds.HasValue && now < sd.CrackBuffEnds.Value;

    private static bool IsWeeded(KasinoShopProfileStateDataModel sd, DateTimeOffset now)
        => sd.WeedBuffEnds.HasValue && now < sd.WeedBuffEnds.Value;

    private static bool InRehab(KasinoShopProfileStateDataModel sd, DateTimeOffset now)
        => sd.RehabUntil.HasValue && now < sd.RehabUntil.Value;

    private static bool HasSoberChip(KasinoShopProfileStateDataModel sd, DateTimeOffset now)
        => sd.RehabUntil.HasValue && !InRehab(sd, now);

    private static bool CaliforniaSober(KasinoShopProfileStateDataModel sd, DateTimeOffset now)
        => HasSoberChip(sd, now) && sd.WeedBuffEnds.HasValue && sd.RehabStarted.HasValue && sd.WeedBuffEnds.Value > sd.RehabStarted.Value;

    private static int DaysSober(KasinoShopProfileStateDataModel sd, DateTimeOffset now)
        => sd.RehabStarted.HasValue ? Math.Max(0, (now - sd.RehabStarted.Value).Days) : 0;

    private static int GetCrackTolerance(KasinoShopProfileStateDataModel sd, DateTimeOffset now)
    {
        if (HasSoberChip(sd, now) || !sd.LastSmokedCrack.HasValue) return 0;
        var daysSince = Math.Max(0, (now - sd.LastSmokedCrack.Value).Days);
        return Math.Max(0, sd.SavedTolerance - daysSince);
    }

    private static DateTimeOffset GetPsychosisUntil(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings)
    {
        if (!sd.LastSmokedCrack.HasValue) return DateTimeOffset.MinValue;
        return sd.LastSmokedCrack.Value + TimeSpan.FromDays(sd.SavedTolerance + settings.PsychosisClearDays);
    }

    private static bool IsPsychotic(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings, DateTimeOffset now)
        => sd.PsychosisSince.HasValue && !HasSoberChip(sd, now) && now < GetPsychosisUntil(sd, settings);

    private static bool IsInWithdrawal(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings, DateTimeOffset now)
        => !IsCracked(sd, now) && !IsPsychotic(sd, settings, now) && GetCrackTolerance(sd, now) > 0;

    private static decimal GetWithdrawalStrength(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var basePenalty = Math.Min(settings.MaxWithdrawal, GetCrackTolerance(sd, now) * settings.WithdrawalPerTolerance);
        return IsWeeded(sd, now) ? basePenalty * (decimal)settings.WeedCalm : basePenalty;
    }

    private static double GetPsychosisLowFlipChance(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        if (!sd.PsychosisSince.HasValue) return settings.PsychosisStartLowFlipChance;
        var days = Math.Max(0, (now - sd.PsychosisSince.Value).TotalDays);
        return Math.Max(settings.PsychosisMinLowFlipChance, settings.PsychosisStartLowFlipChance - settings.PsychosisLowFlipLossPerDay * days);
    }

    private static double GetPsychosisDepth(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        if (!sd.PsychosisSince.HasValue || settings.PsychosisDeepDays <= 0) return 0;
        return Math.Clamp((now - sd.PsychosisSince.Value).TotalDays / settings.PsychosisDeepDays, 0, 1);
    }

    private static decimal GetPsychosisStrength(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings)
        => Math.Min(settings.PsychosisMaxStrength, settings.PsychosisStartStrength + settings.PsychosisStrengthPerFlip * sd.PsychosisFlips);

    private static DateTimeOffset GetRecoveredAt(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        if (IsPsychotic(sd, settings, now)) return GetPsychosisUntil(sd, settings);
        if (!sd.LastSmokedCrack.HasValue) return now;
        return sd.LastSmokedCrack.Value + TimeSpan.FromDays(sd.SavedTolerance);
    }

    private static TimeSpan GetRehabLength(KasinoShopProfileStateDataModel sd, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var tolerance = GetCrackTolerance(sd, now);
        var psychotic = IsPsychotic(sd, settings, now);
        var length = TimeSpan.FromDays(Math.Max(settings.MinRehabDays, tolerance * settings.RehabDaysPerDose) + (psychotic ? settings.PsychosisRehabDays : 0));
        var waiting = GetRecoveredAt(sd, settings, now) - now;
        if (waiting < TimeSpan.Zero) waiting = TimeSpan.Zero;
        return waiting < length ? waiting : length;
    }

    private static void SyncProfileStateFlags(KasinoShopProfileDbModel profile, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var sd = profile.StateData;
        var flags = KasinoShopProfileStateFlags.None;

        if (profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
            flags |= KasinoShopProfileStateFlags.IsSponsored;
        if (IsWeeded(sd, now))
            flags |= KasinoShopProfileStateFlags.IsWeeded;
        if (IsCracked(sd, now))
            flags |= KasinoShopProfileStateFlags.IsCracked;
        if (IsInWithdrawal(sd, settings, now))
            flags |= KasinoShopProfileStateFlags.IsInWithdrawal;
        if (IsLoanable(sd, now))
            flags |= KasinoShopProfileStateFlags.IsLoanable;
        if (InRehab(sd, now))
            flags |= KasinoShopProfileStateFlags.InRehab;
        if (HasSoberChip(sd, now))
            flags |= KasinoShopProfileStateFlags.HasSoberChip;
        if (IsPsychotic(sd, settings, now))
            flags |= KasinoShopProfileStateFlags.IsPsychotic;
        if (sd.PsychosisHigh)
            flags |= KasinoShopProfileStateFlags.PsychosisHigh;
        if (sd.PsychosisBaited)
            flags |= KasinoShopProfileStateFlags.PsychosisBaited;

        profile.State = flags;
    }

    private static bool IsActiveLoanState(LoanState state)
        => state is LoanState.Active or LoanState.Delinquent or LoanState.Default;

    private static async Task<decimal> GetOutstandingLoanBalanceAsync(ApplicationDbContext db, int profileId, CancellationToken ct)
    {
        var amounts = await db.KasinoShopLoans
            .Where(l => l.BorrowerId == profileId &&
                        (l.State == LoanState.Active || l.State == LoanState.Delinquent || l.State == LoanState.Default))
            .Select(l => l.PayoutAmount)
            .ToListAsync(ct);
        return amounts.Sum();
    }

    private static decimal GetOutstandingLoanBalanceFromLoaded(KasinoShopProfileDbModel profile)
        => profile.LoansTaken.Where(l => IsActiveLoanState(l.State)).Sum(l => l.PayoutAmount);

    private static decimal GetNetKryptoBalance(decimal kryptoBalance, decimal outstandingLoans)
        => kryptoBalance - outstandingLoans;

    private static async Task<string> FormatBalanceTextAsync(decimal kryptoBalance, decimal outstandingLoans)
    {
        var net = GetNetKryptoBalance(kryptoBalance, outstandingLoans);
        var suffix = outstandingLoans > 0 ? $"| Net Balance: {await net.FormatKasinoCurrencyAsync()}" : "";
        return $"Balance: {await kryptoBalance.FormatKasinoCurrencyAsync()}{suffix}";
    }

    public async Task<string> FormatBalanceAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        var outstanding = await GetOutstandingLoanBalanceAsync(db, profile.Id, ct);
        return await FormatBalanceTextAsync(profile.KryptoBalance, outstanding);
    }

    public async Task PrintBalanceAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await SendChatAsync(await FormatBalanceAsync(gambler, ct), autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task SetDifficultyAsync(GamblerDbModel gambler, string difficulty, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        profile.Difficulty = difficulty;
        await db.SaveChangesAsync(ct);
    }

    public async Task<string?> GetDifficultyAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var difficulty = await db.KasinoShopProfiles
            .AsNoTracking()
            .Where(p => p.UserId == gambler.User.Id)
            .Select(p => p.Difficulty)
            .FirstOrDefaultAsync(ct);
        return string.IsNullOrEmpty(difficulty) ? null : difficulty;
    }

    public async Task UpdateGamblerAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);

        if (profile.LastGamblerId == gambler.Id)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, gambler ID is already matching.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.LastGamblerId = gambler.Id;
        await db.SaveChangesAsync(ct);
        await SendChatAsync($"{gambler.User.FormatUsername()}, shop gambler ID successfully updated.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task<(bool Met, decimal Remaining)> GetWagerRequirementStatusAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        var wagered = profile.StateData.SponsorWagerAmount ?? 0m;
        var required = profile.StateData.SponsorWagerRequirement ?? 0m;
        var remaining = Math.Max(0m, required - wagered);
        return (wagered >= required, remaining);
    }

    public async Task<decimal> GetHouseEdgeModifierAsync(GamblerDbModel gambler, decimal wager, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await db.KasinoShopProfiles
            .AsNoTracking()
            .Include(p => p.Assets)
            .ThenInclude(a => a.Investment)
            .FirstOrDefaultAsync(p => p.UserId == gambler.User.Id, ct);

        if (profile == null) return DefaultHouseEdgeModifier;

        var now = DateTimeOffset.UtcNow;
        var sd = profile.StateData;

        if (IsPsychotic(sd, settings, now))
        {
            var high = sd.PsychosisHigh
                ? wager <= sd.PsychosisUsualBet * sd.PsychosisPatience
                : sd.PsychosisBaited && wager <= sd.PsychosisUsualBet * settings.PsychosisTinyBetRatio;
            var strength = GetPsychosisStrength(sd, settings);
            return DefaultHouseEdgeModifier + (high ? strength : -strength);
        }

        decimal drugs = 0m;
        if (IsCracked(sd, now))
        {
            drugs = settings.CrackWinRateBonus * Math.Min(sd.CrackHighDoses, settings.MaxCrackStack);
        }
        else if (IsInWithdrawal(sd, settings, now))
        {
            drugs = -GetWithdrawalStrength(sd, settings, now);
        }

        if (IsWeeded(sd, now) && !IsInWithdrawal(sd, settings, now))
        {
            drugs += settings.WeedWinRateBonus;
        }

        drugs += GetSkinBonus(profile, profile.Assets, SkinBuff.WinRate, settings);
        return DefaultHouseEdgeModifier + drugs;
    }

    public async Task ProcessDepositAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        if (amount <= 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, deposit amount must be positive.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        var outstanding = await GetOutstandingLoanBalanceAsync(db, profile.Id, ct);

        if (amount > profile.KryptoBalance)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you don't have enough krypto to deposit {await amount.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var newKasinoBalance = await ModifyGamblerBalanceInTxAsync(db, gambler.Id, amount, TransactionSourceEventType.Deposit, "KasinoShop deposit", now, ct);

        profile.KryptoBalance -= amount;
        profile.StateData.StatTracker.TotalDeposited += amount;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, you deposited {await amount.FormatKasinoCurrencyAsync()} to your kasino balance. Kasino Balance: {await newKasinoBalance.FormatKasinoCurrencyAsync()} | {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessWithdrawAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        if (amount <= 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, withdraw amount must be positive.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        var trackedGambler = await db.Gamblers.FirstOrDefaultAsync(g => g.Id == gambler.Id, ct)
            ?? throw new InvalidOperationException($"Gambler ID {gambler.Id} not found.");

        if (amount > trackedGambler.Balance)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you don't have enough to withdraw {await amount.FormatKasinoCurrencyAsync()}. Balance: {await trackedGambler.Balance.FormatKasinoCurrencyAsync()}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var wagered = profile.StateData.SponsorWagerAmount ?? 0m;
        var required = profile.StateData.SponsorWagerRequirement ?? 0m;
        if (wagered < required)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you cannot withdraw until you have completed your wagering requirements. You have wagered {wagered:N2} / {required:N2} KKK.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var newKasinoBalance = await ModifyGamblerBalanceInTxAsync(db, gambler.Id, -amount, TransactionSourceEventType.Withdraw, "KasinoShop withdraw", now, ct);

        profile.KryptoBalance += amount;
        profile.StateData.StatTracker.TotalWithdrawn += amount;
        var outstanding = await GetOutstandingLoanBalanceAsync(db, profile.Id, ct);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, you withdrew {await amount.FormatKasinoCurrencyAsync()} to your krypto balance. Kasino Balance: {await newKasinoBalance.FormatKasinoCurrencyAsync()} | {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ResetAllProfilesAsync(CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.KasinoShopAssetValueChanges.ExecuteDeleteAsync(ct);
        await db.KasinoShopInvestments.ExecuteDeleteAsync(ct);
        await db.KasinoShopAssets.ExecuteDeleteAsync(ct);
        await db.KasinoShopLoans.ExecuteDeleteAsync(ct);
        await db.KasinoShopProfiles.ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<decimal> ModifyGamblerBalanceInTxAsync(
        ApplicationDbContext db,
        int gamblerId,
        decimal effect,
        TransactionSourceEventType eventSource,
        string? comment,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var gambler = await db.Gamblers.FirstOrDefaultAsync(g => g.Id == gamblerId, ct)
            ?? throw new InvalidOperationException($"Could not find gambler entity with ID {gamblerId}");

        gambler.Balance += effect;
        db.Transactions.Add(new TransactionDbModel
        {
            Gambler = gambler,
            EventSource = eventSource,
            Effect = effect,
            Time = now,
            TimeUnixEpochSeconds = now.ToUnixTimeSeconds(),
            Comment = comment,
            From = null,
            NewBalance = gambler.Balance
        });

        return gambler.Balance;
    }

    private static int GetSponsorLevel(decimal sponsorXp, ShopSettingsSnapshot settings)
        => settings.SponsorLevels.Count(l => sponsorXp >= l.Xp);

    private static decimal GetSponsorBonus(decimal sponsorXp, ShopSettingsSnapshot settings)
    {
        if (settings.SponsorLevels.Count == 0) return 0m;
        var level = GetSponsorLevel(sponsorXp, settings);
        if (level <= 0) return 0m;
        var index = Math.Min(level, settings.SponsorLevels.Count) - 1;
        return settings.SponsorLevels[index].Bonus;
    }

    private static string FormatSponsorProgress(decimal sponsorXp, ShopSettingsSnapshot settings)
    {
        var level = GetSponsorLevel(sponsorXp, settings);
        var next = level < settings.SponsorLevels.Count ? $" / {settings.SponsorLevels[level].Xp:N0}" : "";
        return $"Sponsor level {level} ({sponsorXp:N0}{next} XP)";
    }

    private static KasinoShopProfileAssetDbModel? GetEquippedSkin(KasinoShopProfileDbModel profile, IEnumerable<KasinoShopProfileAssetDbModel> assets)
    {
        if (!profile.StateData.EquippedSkinAssetId.HasValue) return null;
        return assets.FirstOrDefault(a =>
            a.Id == profile.StateData.EquippedSkinAssetId.Value &&
            a.AssetType == AssetType.Investment &&
            a.Investment?.InvestmentType == InvestmentType.Skin);
    }

    private static decimal GetSkinBonus(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        SkinBuff buff,
        ShopSettingsSnapshot settings)
    {
        var skin = GetEquippedSkin(profile, assets);
        if (skin == null) return 0m;

        var extra = GetSkinExtra(skin);
        if (extra == null || string.IsNullOrEmpty(extra.Tag)) return 0m;
        if (!settings.SkinBuffs.TryGetValue(extra.Tag, out var entry)) return 0m;

        if (entry.Buff == SkinBuff.Rigged && buff == SkinBuff.WinRate)
        {
            var day = (int)(DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).TotalDays;
            var seed = unchecked(day * 7919 + profile.UserId);
            return new Random(seed).Next(100) < 50 ? entry.Amount : -entry.Amount;
        }

        return entry.Buff == buff ? entry.Amount : 0m;
    }

    private static bool CanSmash(IEnumerable<KasinoShopProfileAssetDbModel> assets)
        => assets.Any(a =>
            a.AssetType != AssetType.Investment ||
            (a.Investment != null && a.Investment.InvestmentType != InvestmentType.Skin && a.Investment.InvestmentType != InvestmentType.Stake));

    private static KasinoShopProfileAssetDbModel? GetMostExpensiveAsset(IEnumerable<KasinoShopProfileAssetDbModel> assets)
        => assets.OrderByDescending(a => a.CurrentValue).FirstOrDefault();

    private static async Task<decimal> CalculateNetWorthAsync(
        ApplicationDbContext db,
        KasinoShopProfileDbModel profile,
        decimal kasinoBalance,
        ShopSettingsSnapshot settings,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var outstanding = await GetOutstandingLoanBalanceAsync(db, profile.Id, ct);
        decimal assetsTotal = 0m;
        foreach (var asset in profile.Assets)
        {
            await ApplyPendingInterestAndTaxesAsync(db, asset, settings, now, ct);
            assetsTotal += asset.CurrentValue;
        }
        return GetNetKryptoBalance(profile.KryptoBalance, outstanding) + kasinoBalance + assetsTotal;
    }
}
