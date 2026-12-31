using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Settings;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services.KasinoShop;

public partial class KasinoShopService
{
    public async Task EnsureProfileAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var created = false;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var exists = await db.KasinoShopProfiles.AnyAsync(p => p.UserId == gambler.User.Id, ct);
            if (exists) return;

            await LoadOrCreateProfileAsync(db, gambler, ct);
            created = true;
        }
        finally
        {
            _dbWriteLock.Release();
        }

        if (created)
        {
            await SendChatAsync($"Creating profile for {gambler.User.FormatUsername()}...", autoDeleteAfter: TimeSpan.FromSeconds(10));
        }
    }

    private static IQueryable<KasinoShopProfileDbModel> BuildProfileQuery(
        ApplicationDbContext db,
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

        if (includeLoans || (includeAssets && includeValueChanges))
        {
            query = query.AsSplitQuery();
        }

        return query;
    }

    private static KasinoShopProfileDbModel NormalizeProfileStateData(KasinoShopProfileDbModel profile)
    {
        profile.StateData ??= new KasinoShopProfileStateDataModel();
        profile.StateData.StatTracker ??= new KasinoShopStatTrackerModel();
        profile.StateData.StatTracker.GameStats ??= new List<KasinoShopGameWagerStatModel>();
        profile.StateData.ShoeMarketOffers ??= new List<ShoeOfferModel>();
        return profile;
    }

    private static async Task<KasinoShopProfileDbModel?> LoadProfileAsync(
        ApplicationDbContext db,
        GamblerDbModel gambler,
        bool createIfMissing = true,
        bool includeAssets = false,
        bool includeLoans = false,
        bool includeValueChanges = false,
        CancellationToken ct = default)
    {
        var profile = await BuildProfileQuery(db, includeAssets, includeLoans, includeValueChanges)
            .FirstOrDefaultAsync(p => p.UserId == gambler.User.Id, ct);

        if (profile != null)
        {
            return NormalizeProfileStateData(profile);
        }

        if (!createIfMissing)
        {
            return null;
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopDefaultKreditScore,
            BuiltIn.Keys.KasinoShopShoePriceRanges
        ]);
        var defaultKreditScore = settings[BuiltIn.Keys.KasinoShopDefaultKreditScore].ToType<decimal>();
        var shoePriceRanges = settings[BuiltIn.Keys.KasinoShopShoePriceRanges].JsonDeserialize<Dictionary<ShoeBrand, ShoePriceRangeSetting>>() ?? new();

        var now = DateTimeOffset.UtcNow;
        var offers = RollShoeOffers(gambler, shoePriceRanges);
        profile = new KasinoShopProfileDbModel
        {
            UserId = gambler.User.Id,
            LastGamblerId = gambler.Id,
            Difficulty = "",
            KryptoBalance = 0m,
            State = KasinoShopProfileStateFlags.None,
            StateData = new KasinoShopProfileStateDataModel
            {
                KreditScore = defaultKreditScore,
                HouseEdgeModifier = 0m,
                SponsorWagerAmount = 0m,
                SponsorWagerRequirement = 0m,
                ShoeMarketOpened = now,
                ShoeMarketOffers = offers,
                StatTracker = new KasinoShopStatTrackerModel()
            }
        };

        db.KasinoShopProfiles.Add(profile);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.Entry(profile).State = EntityState.Detached;
            var existing = await BuildProfileQuery(db, includeAssets, includeLoans, includeValueChanges)
                .FirstOrDefaultAsync(p => p.UserId == gambler.User.Id, ct);
            if (existing != null)
            {
                return NormalizeProfileStateData(existing);
            }
            throw;
        }

        // Attach navigation for immediate formatting inside the same context
        if (profile.User == null!)
        {
            await db.Entry(profile).Reference(p => p.User).LoadAsync(ct);
        }

        return NormalizeProfileStateData(profile);
    }

    private static async Task<KasinoShopProfileDbModel?> LoadProfileByKfIdAsync(
        ApplicationDbContext db,
        int kfId,
        bool includeAssets = false,
        bool includeLoans = false,
        bool includeValueChanges = false,
        CancellationToken ct = default)
    {
        var profile = await BuildProfileQuery(db, includeAssets, includeLoans, includeValueChanges)
            .FirstOrDefaultAsync(p => p.User.KfId == kfId, ct);

        return profile == null ? null : NormalizeProfileStateData(profile);
    }

    private static async Task<KasinoShopProfileDbModel> LoadOrCreateProfileAsync(
        ApplicationDbContext db,
        GamblerDbModel gambler,
        CancellationToken ct,
        bool includeAssets = false,
        bool includeLoans = false,
        bool includeValueChanges = false)
    {
        return (await LoadProfileAsync(db, gambler, createIfMissing: true, includeAssets, includeLoans, includeValueChanges, ct))!;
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

    private static DateTimeOffset GetPsychosisUntil(KasinoShopProfileStateDataModel sd, double psychosisClearDays)
    {
        if (!sd.LastSmokedCrack.HasValue) return DateTimeOffset.MinValue;
        return sd.LastSmokedCrack.Value + TimeSpan.FromDays(sd.SavedTolerance + psychosisClearDays);
    }

    private static bool IsPsychotic(KasinoShopProfileStateDataModel sd, double psychosisClearDays, DateTimeOffset now)
        => sd.PsychosisSince.HasValue && !HasSoberChip(sd, now) && now < GetPsychosisUntil(sd, psychosisClearDays);

    private static bool IsInWithdrawal(KasinoShopProfileStateDataModel sd, double psychosisClearDays, DateTimeOffset now)
        => !IsCracked(sd, now) && !IsPsychotic(sd, psychosisClearDays, now) && GetCrackTolerance(sd, now) > 0;

    private static decimal GetWithdrawalStrength(
        KasinoShopProfileStateDataModel sd,
        decimal maxWithdrawal,
        decimal withdrawalPerTolerance,
        double weedCalm,
        DateTimeOffset now)
    {
        var basePenalty = Math.Min(maxWithdrawal, GetCrackTolerance(sd, now) * withdrawalPerTolerance);
        return IsWeeded(sd, now) ? basePenalty * (decimal)weedCalm : basePenalty;
    }

    private static double GetPsychosisLowFlipChance(
        KasinoShopProfileStateDataModel sd,
        double startLowFlipChance,
        double lowFlipLossPerDay,
        double minLowFlipChance,
        DateTimeOffset now)
    {
        if (!sd.PsychosisSince.HasValue) return startLowFlipChance;
        var days = Math.Max(0, (now - sd.PsychosisSince.Value).TotalDays);
        return Math.Max(minLowFlipChance, startLowFlipChance - lowFlipLossPerDay * days);
    }

    private static double GetPsychosisDepth(KasinoShopProfileStateDataModel sd, double psychosisDeepDays, DateTimeOffset now)
    {
        if (!sd.PsychosisSince.HasValue || psychosisDeepDays <= 0) return 0;
        return Math.Clamp((now - sd.PsychosisSince.Value).TotalDays / psychosisDeepDays, 0, 1);
    }

    private static decimal GetPsychosisStrength(
        KasinoShopProfileStateDataModel sd,
        decimal maxStrength,
        decimal startStrength,
        decimal strengthPerFlip)
        => Math.Min(maxStrength, startStrength + strengthPerFlip * sd.PsychosisFlips);

    private static DateTimeOffset GetRecoveredAt(KasinoShopProfileStateDataModel sd, double psychosisClearDays, DateTimeOffset now)
    {
        if (IsPsychotic(sd, psychosisClearDays, now)) return GetPsychosisUntil(sd, psychosisClearDays);
        if (!sd.LastSmokedCrack.HasValue) return now;
        return sd.LastSmokedCrack.Value + TimeSpan.FromDays(sd.SavedTolerance);
    }

    private static TimeSpan GetRehabLength(
        KasinoShopProfileStateDataModel sd,
        double psychosisClearDays,
        double minRehabDays,
        double rehabDaysPerDose,
        double psychosisRehabDays,
        DateTimeOffset now)
    {
        var tolerance = GetCrackTolerance(sd, now);
        var psychotic = IsPsychotic(sd, psychosisClearDays, now);
        var length = TimeSpan.FromDays(Math.Max(minRehabDays, tolerance * rehabDaysPerDose) + (psychotic ? psychosisRehabDays : 0));
        var waiting = GetRecoveredAt(sd, psychosisClearDays, now) - now;
        if (waiting < TimeSpan.Zero) waiting = TimeSpan.Zero;
        return waiting < length ? waiting : length;
    }

    private static void SyncProfileStateFlags(KasinoShopProfileDbModel profile, double psychosisClearDays, DateTimeOffset now)
    {
        var sd = profile.StateData;
        var flags = KasinoShopProfileStateFlags.None;

        if (profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
            flags |= KasinoShopProfileStateFlags.IsSponsored;
        if (IsWeeded(sd, now))
            flags |= KasinoShopProfileStateFlags.IsWeeded;
        if (IsCracked(sd, now))
            flags |= KasinoShopProfileStateFlags.IsCracked;
        if (IsInWithdrawal(sd, psychosisClearDays, now))
            flags |= KasinoShopProfileStateFlags.IsInWithdrawal;
        if (IsLoanable(sd, now))
            flags |= KasinoShopProfileStateFlags.IsLoanable;
        if (InRehab(sd, now))
            flags |= KasinoShopProfileStateFlags.InRehab;
        if (HasSoberChip(sd, now))
            flags |= KasinoShopProfileStateFlags.HasSoberChip;
        if (IsPsychotic(sd, psychosisClearDays, now))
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
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
        var outstanding = await GetOutstandingLoanBalanceAsync(db, profile.Id, ct);
        return await FormatBalanceTextAsync(profile.KryptoBalance, outstanding);
    }

    public async Task PrintBalanceAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await SendChatAsync(await FormatBalanceAsync(gambler, ct), autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task SetDifficultyAsync(GamblerDbModel gambler, string difficulty, CancellationToken ct = default)
    {
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
            profile.Difficulty = difficulty;
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _dbWriteLock.Release();
        }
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
        var alreadyMatching = false;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);

            if (profile.LastGamblerId == gambler.Id)
            {
                alreadyMatching = true;
            }
            else
            {
                profile.LastGamblerId = gambler.Id;
                await db.SaveChangesAsync(ct);
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        var message = alreadyMatching
            ? $"{gambler.User.FormatUsername()}, gambler ID is already matching."
            : $"{gambler.User.FormatUsername()}, shop gambler ID successfully updated.";
        await SendChatAsync(message, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task<(bool Met, decimal Remaining)> GetWagerRequirementStatusAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
        var wagered = profile.StateData.SponsorWagerAmount ?? 0m;
        var required = profile.StateData.SponsorWagerRequirement ?? 0m;
        var remaining = Math.Max(0m, required - wagered);
        return (wagered >= required, remaining);
    }

    public async Task<decimal> GetHouseEdgeModifierAsync(GamblerDbModel gambler, decimal wager, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var profile = await BuildProfileQuery(db, includeAssets: true)
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == gambler.User.Id, ct);

        if (profile == null) return DefaultHouseEdgeModifier;

        NormalizeProfileStateData(profile);
        var now = DateTimeOffset.UtcNow;
        var sd = profile.StateData;

        var psychosisClearDays = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopPsychosisClearDays)).ToType<double>();
        if (IsPsychotic(sd, psychosisClearDays, now))
        {
            var psySettings = await SettingsProvider.GetMultipleValuesAsync([
                BuiltIn.Keys.KasinoShopPsychosisTinyBetRatio,
                BuiltIn.Keys.KasinoShopPsychosisMaxStrength,
                BuiltIn.Keys.KasinoShopPsychosisStartStrength,
                BuiltIn.Keys.KasinoShopPsychosisStrengthPerFlip
            ]);
            var tinyBetRatio = psySettings[BuiltIn.Keys.KasinoShopPsychosisTinyBetRatio].ToType<decimal>();
            var maxStrength = psySettings[BuiltIn.Keys.KasinoShopPsychosisMaxStrength].ToType<decimal>();
            var startStrength = psySettings[BuiltIn.Keys.KasinoShopPsychosisStartStrength].ToType<decimal>();
            var strengthPerFlip = psySettings[BuiltIn.Keys.KasinoShopPsychosisStrengthPerFlip].ToType<decimal>();

            var high = sd.PsychosisHigh
                ? wager <= sd.PsychosisUsualBet * sd.PsychosisPatience
                : sd.PsychosisBaited && wager <= sd.PsychosisUsualBet * tinyBetRatio;
            var strength = GetPsychosisStrength(sd, maxStrength, startStrength, strengthPerFlip);
            return DefaultHouseEdgeModifier + (high ? strength : -strength);
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopSkinBuffs
        ]);
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        decimal drugs = 0m;
        if (IsCracked(sd, now))
        {
            var crackSettings = await SettingsProvider.GetMultipleValuesAsync([
                BuiltIn.Keys.KasinoShopCrackWinRateBonus,
                BuiltIn.Keys.KasinoShopMaxCrackStack
            ]);
            var crackBonus = crackSettings[BuiltIn.Keys.KasinoShopCrackWinRateBonus].ToType<decimal>();
            var maxCrackStack = crackSettings[BuiltIn.Keys.KasinoShopMaxCrackStack].ToType<int>();
            drugs = crackBonus * Math.Min(sd.CrackHighDoses, maxCrackStack);
        }
        else if (IsInWithdrawal(sd, psychosisClearDays, now))
        {
            var wdSettings = await SettingsProvider.GetMultipleValuesAsync([
                BuiltIn.Keys.KasinoShopMaxWithdrawal,
                BuiltIn.Keys.KasinoShopWithdrawalPerTolerance,
                BuiltIn.Keys.KasinoShopWeedCalm
            ]);
            drugs = -GetWithdrawalStrength(
                sd,
                wdSettings[BuiltIn.Keys.KasinoShopMaxWithdrawal].ToType<decimal>(),
                wdSettings[BuiltIn.Keys.KasinoShopWithdrawalPerTolerance].ToType<decimal>(),
                wdSettings[BuiltIn.Keys.KasinoShopWeedCalm].ToType<double>(),
                now);
        }

        if (IsWeeded(sd, now) && !IsInWithdrawal(sd, psychosisClearDays, now))
        {
            drugs += (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopWeedWinRateBonus)).ToType<decimal>();
        }

        drugs += GetSkinBonus(profile, profile.Assets, SkinBuff.WinRate, skinBuffs);
        return DefaultHouseEdgeModifier + drugs;
    }

    public async Task ProcessDepositAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        if (amount <= 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, deposit amount must be positive.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        string reply;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
            var outstanding = await GetOutstandingLoanBalanceAsync(db, profile.Id, ct);

            if (amount > profile.KryptoBalance)
            {
                await tx.RollbackAsync(ct);
                reply = $"{gambler.User.FormatUsername()}, you don't have enough krypto to deposit {await amount.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
            }
            else
            {
                var now = DateTimeOffset.UtcNow;
                var newKasinoBalance = await ModifyGamblerBalanceInTxAsync(db, gambler.Id, amount, TransactionSourceEventType.Deposit, "KasinoShop deposit", now, ct);

                profile.KryptoBalance -= amount;
                profile.StateData.StatTracker.TotalDeposited += amount;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                reply = $"{gambler.User.FormatUsername()}, you deposited {await amount.FormatKasinoCurrencyAsync()} to your kasino balance. Kasino Balance: {await newKasinoBalance.FormatKasinoCurrencyAsync()} | {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessWithdrawAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        if (amount <= 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, withdraw amount must be positive.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var minWithdraw = await GetMinimumWithdrawAsync(ct);
        if (amount < minWithdraw)
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, minimum withdraw amount is {await minWithdraw.FormatKasinoCurrencyAsync()}.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        string reply;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
            var trackedGambler = await db.Gamblers.FirstOrDefaultAsync(g => g.Id == gambler.Id, ct)
                ?? throw new InvalidOperationException($"Gambler ID {gambler.Id} not found.");

            if (amount > trackedGambler.Balance)
            {
                await tx.RollbackAsync(ct);
                reply = $"{gambler.User.FormatUsername()}, you don't have enough to withdraw {await amount.FormatKasinoCurrencyAsync()}. Balance: {await trackedGambler.Balance.FormatKasinoCurrencyAsync()}";
            }
            else
            {
                var wagered = profile.StateData.SponsorWagerAmount ?? 0m;
                var required = profile.StateData.SponsorWagerRequirement ?? 0m;
                if (wagered < required)
                {
                    await tx.RollbackAsync(ct);
                    reply = $"{gambler.User.FormatUsername()}, you cannot withdraw until you have completed your wagering requirements. You have wagered {wagered:N2} / {required:N2} KKK.";
                }
                else
                {
                    var now = DateTimeOffset.UtcNow;
                    var newKasinoBalance = await ModifyGamblerBalanceInTxAsync(db, gambler.Id, -amount, TransactionSourceEventType.Withdraw, "KasinoShop withdraw", now, ct);

                    profile.KryptoBalance += amount;
                    profile.StateData.StatTracker.TotalWithdrawn += amount;
                    var outstanding = await GetOutstandingLoanBalanceAsync(db, profile.Id, ct);

                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);

                    reply = $"{gambler.User.FormatUsername()}, you withdrew {await amount.FormatKasinoCurrencyAsync()} to your krypto balance. Kasino Balance: {await newKasinoBalance.FormatKasinoCurrencyAsync()} | {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ResetAllProfilesAsync(CancellationToken ct = default)
    {
        await _dbWriteLock.WaitAsync(ct);
        try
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
        finally
        {
            _dbWriteLock.Release();
        }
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

    private static int GetSponsorLevel(decimal sponsorXp, List<SponsorLevelSettingEntry> sponsorLevels)
        => sponsorLevels.Count(l => sponsorXp >= l.Xp);

    private static decimal GetSponsorBonus(decimal sponsorXp, List<SponsorLevelSettingEntry> sponsorLevels)
    {
        if (sponsorLevels.Count == 0) return 0m;
        var level = GetSponsorLevel(sponsorXp, sponsorLevels);
        if (level <= 0) return 0m;
        var index = Math.Min(level, sponsorLevels.Count) - 1;
        return sponsorLevels[index].Bonus;
    }

    private static string FormatSponsorProgress(decimal sponsorXp, List<SponsorLevelSettingEntry> sponsorLevels)
    {
        var level = GetSponsorLevel(sponsorXp, sponsorLevels);
        var next = level < sponsorLevels.Count ? $" / {sponsorLevels[level].Xp:N0}" : "";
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
        Dictionary<string, SkinBuffSettingEntry> skinBuffs)
    {
        var skin = GetEquippedSkin(profile, assets);
        if (skin == null) return 0m;

        var extra = GetSkinExtra(skin);
        if (extra == null || string.IsNullOrEmpty(extra.Tag)) return 0m;
        if (!skinBuffs.TryGetValue(extra.Tag, out var entry)) return 0m;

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
        DateTimeOffset now,
        CancellationToken ct)
    {
        var outstanding = await GetOutstandingLoanBalanceAsync(db, profile.Id, ct);
        decimal assetsTotal = 0m;
        foreach (var asset in profile.Assets)
        {
            await ApplyPendingInterestAndTaxesAsync(db, asset, now, ct);
            assetsTotal += asset.CurrentValue;
        }
        return GetNetKryptoBalance(profile.KryptoBalance, outstanding) + kasinoBalance + assetsTotal;
    }
}
