using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Settings;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services.KasinoShop;

public partial class KasinoShopService
{
    public async Task PrintLoansListAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeLoans: true);

        var activeLoans = profile.LoansTaken
            .Concat(profile.LoansOwed)
            .Where(l => IsActiveLoanState(l.State))
            .DistinctBy(l => l.Id)
            .OrderByDescending(l => l.CreatedUnixEpochSeconds)
            .ToList();

        var message = gambler.User.FormatUsername();
        var msg = await SendChatAsync(message);
        var arrived = await _bot.WaitForChatMessageAsync(msg, ct: ct);
        var messageUuid = msg.ChatMessageUuid;
        if (!arrived || string.IsNullOrEmpty(messageUuid))
        {
            return;
        }

        if (activeLoans.Count == 0)
        {
            message += " is debt free!";
            await _bot.KfClient.EditMessageAsync(messageUuid, message, ct: ct);
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            await _bot.KfClient.DeleteMessageAsync(messageUuid, ct: ct);
            return;
        }

        foreach (var loan in activeLoans)
        {
            var owed = await loan.PayoutAmount.FormatKasinoCurrencyAsync();
            string line;
            if (loan.LenderId == profile.Id)
            {
                var borrowerName = loan.Borrower.User.FormatUsername();
                line = $"is owed {owed} by {borrowerName}({loan.Borrower.User.KfId})";
            }
            else
            {
                var lenderName = loan.Lender.User.FormatUsername();
                line = $"owes {lenderName}({loan.Lender.User.KfId}) {owed}";
            }

            message += $"[br]{line}";
            await _bot.KfClient.EditMessageAsync(messageUuid, message, ct: ct);
            await Task.Delay(10, ct);
        }

        await Task.Delay(TimeSpan.FromSeconds(10), ct);
        await _bot.KfClient.DeleteMessageAsync(messageUuid, ct: ct);
    }

    public async Task ProcessBegAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
        var now = DateTimeOffset.UtcNow;

        if (IsLoanable(profile.StateData, now))
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}(ID: {gambler.User.KfId}) is really begging for a loan dewd. They can probably be trusted with up to {await profile.StateData.KreditScore.FormatKasinoCurrencyAsync()} in krypto and will pay you back ASAP frfr.",
                autoDeleteAfter: TimeSpan.FromSeconds(30));
            return;
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopBegDurationMinutes,
            BuiltIn.Keys.KasinoShopPsychosisClearDays
        ]);
        var duration = TimeSpan.FromMinutes(settings[BuiltIn.Keys.KasinoShopBegDurationMinutes].ToType<double>());
        var psychosisClearDays = settings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();

        profile.StateData.LoanableUntil = now + duration;
        SyncProfileStateFlags(profile, psychosisClearDays, now);
        await db.SaveChangesAsync(ct);

        await SendChatAsync(
            $"{gambler.User.FormatUsername()}(ID: {gambler.User.KfId}) is begging for a loan dewd. They can probably be trusted with up to {await profile.StateData.KreditScore.FormatKasinoCurrencyAsync()} in krypto and will pay you back ASAP frfr.",
            autoDeleteAfter: duration);
    }

    public async Task ProcessStopBegAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
        var psychosisClearDays = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopPsychosisClearDays)).ToType<double>();
        var now = DateTimeOffset.UtcNow;

        profile.StateData.LoanableUntil = null;
        SyncProfileStateFlags(profile, psychosisClearDays, now);
        await db.SaveChangesAsync(ct);

        await SendChatAsync($"{gambler.User.FormatUsername()} doesn't want your loans anymore, he's better than that dewd.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessLoanAsync(int recipientKfId, decimal amount, GamblerDbModel lender, CancellationToken ct = default)
    {
        var senderUser = lender.User;
        if (senderUser.KfId == recipientKfId)
        {
            await SendChatAsync($"{senderUser.FormatUsername()}, you can't make a loan to yourself.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await using var db = new ApplicationDbContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var lenderProfile = await LoadOrCreateProfileAsync(db, lender, ct, includeLoans: true);
        var borrowerProfile = await LoadProfileByKfIdAsync(db, recipientKfId, includeLoans: true, ct: ct);

        if (borrowerProfile == null)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{senderUser.FormatUsername()}, no shop profile found for user ID {recipientKfId}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var borrowerName = borrowerProfile.User.FormatUsername();

        if (!IsLoanable(borrowerProfile.StateData, now))
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{senderUser.FormatUsername()}, {borrowerName} doesn't need your loan dewd, they're better than that now.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var existingLent = borrowerProfile.LoansTaken.FirstOrDefault(l => IsActiveLoanState(l.State) && l.LenderId == lenderProfile.Id);
        if (existingLent != null)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{senderUser.FormatUsername()}, you are still awaiting repayment from the following loan:[br]is owed {await existingLent.PayoutAmount.FormatKasinoCurrencyAsync()} by {borrowerName}({borrowerProfile.User.KfId})",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var existingBorrowed = borrowerProfile.LoansOwed.FirstOrDefault(l => IsActiveLoanState(l.State) && l.BorrowerId == lenderProfile.Id);
        if (existingBorrowed != null)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{senderUser.FormatUsername()}, {borrowerName} will not accept a loan from you until you pay back the following loan:[br]owes {borrowerName}({borrowerProfile.User.KfId}) {await existingBorrowed.PayoutAmount.FormatKasinoCurrencyAsync()}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var lenderOutstanding = GetOutstandingLoanBalanceFromLoaded(lenderProfile);
        var lenderNet = GetNetKryptoBalance(lenderProfile.KryptoBalance, lenderOutstanding);
        if (lenderNet < amount)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{senderUser.FormatUsername()}, you can't loan out {await amount.FormatKasinoCurrencyAsync()} when you're only worth {await lenderNet.FormatKasinoCurrencyAsync()}.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (borrowerProfile.StateData.KreditScore < amount)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{senderUser.FormatUsername()}, are you a fool? {borrowerName} can probably only be trusted with up to {await borrowerProfile.StateData.KreditScore.FormatKasinoCurrencyAsync()}.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopMinimumLoan,
            BuiltIn.Keys.KasinoShopLoanInterestMultiplier,
            BuiltIn.Keys.KasinoShopLoanKreditPenaltyRatio
        ]);
        var minimumLoan = settings[BuiltIn.Keys.KasinoShopMinimumLoan].ToType<decimal>();
        var interestMultiplier = settings[BuiltIn.Keys.KasinoShopLoanInterestMultiplier].ToType<decimal>();
        var loanKreditPenaltyRatio = settings[BuiltIn.Keys.KasinoShopLoanKreditPenaltyRatio].ToType<decimal>();

        if (amount < minimumLoan)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{senderUser.FormatUsername()}, you have to loan at least {await minimumLoan.FormatKasinoCurrencyAsync()}.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var targetGambler = await db.Gamblers
            .Where(g => g.User.Id == borrowerProfile.UserId &&
                        g.State != GamblerState.PermanentlyBanned &&
                        g.State != GamblerState.Abandoned &&
                        g.State != GamblerState.EndOfYear2025Liquidated)
            .OrderByDescending(g => g.Id)
            .FirstOrDefaultAsync(ct);

        if (targetGambler == null)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{senderUser.FormatUsername()}, couldn't find an active gambler for {borrowerName}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var owed = amount * interestMultiplier;

        var loan = new KasinoShopProfileLoanDbModel
        {
            BorrowerId = borrowerProfile.Id,
            LenderId = lenderProfile.Id,
            BorrowerGamblerId = targetGambler.Id,
            LenderGamblerId = lender.Id,
            Amount = amount,
            InterestRate = interestMultiplier - 1m,
            OriginalPayoutAmount = owed,
            PayoutAmount = owed,
            RepaidAmount = 0m,
            Created = now,
            CreatedUnixEpochSeconds = now.ToUnixTimeSeconds(),
            State = LoanState.Active
        };

        db.KasinoShopLoans.Add(loan);
        borrowerProfile.StateData.KreditScore -= amount * loanKreditPenaltyRatio;
        lenderProfile.KryptoBalance -= amount;
        await ModifyGamblerBalanceInTxAsync(db, targetGambler.Id, amount, TransactionSourceEventType.Loan, $"Loan from {senderUser.KfUsername}", now, ct);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await SendChatAsync(
            $"{senderUser.FormatUsername()} loaned {await amount.FormatKasinoCurrencyAsync()} to {borrowerName} for {await owed.FormatKasinoCurrencyAsync()} later.",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessRepaymentAsync(GamblerDbModel payer, int lenderKfId, decimal amount, CancellationToken ct = default)
    {
        var payerUser = payer.User;
        await using var db = new ApplicationDbContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var borrowerProfile = await LoadOrCreateProfileAsync(db, payer, ct, includeLoans: true);
        var lenderProfile = await LoadProfileByKfIdAsync(db, lenderKfId, ct: ct);

        if (lenderProfile == null)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{payerUser.FormatUsername()}, no shop profile found for user ID {lenderKfId}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var loan = borrowerProfile.LoansTaken.FirstOrDefault(l => IsActiveLoanState(l.State) && l.LenderId == lenderProfile.Id);
        if (loan == null)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{payerUser.FormatUsername()}, you don't owe {lenderProfile.User.FormatUsername()} anything.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        amount = Math.Min(amount, loan.PayoutAmount);
        if (amount <= 0)
        {
            await tx.RollbackAsync(ct);
            return;
        }

        var trackedPayerGambler = await db.Gamblers.FirstOrDefaultAsync(g => g.Id == payer.Id, ct)
            ?? throw new InvalidOperationException($"Gambler ID {payer.Id} not found.");

        var outstanding = GetOutstandingLoanBalanceFromLoaded(borrowerProfile);
        var takeFromCrypto = Math.Min(amount, Math.Max(0m, borrowerProfile.KryptoBalance));
        var takeFromKasino = amount - takeFromCrypto;

        if (takeFromKasino > trackedPayerGambler.Balance)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync(
                $"{payerUser.FormatUsername()}, you don't have enough to repay {await amount.FormatKasinoCurrencyAsync()}. Kasino: {await trackedPayerGambler.Balance.FormatKasinoCurrencyAsync()} | Krypto: {await FormatBalanceTextAsync(borrowerProfile.KryptoBalance, outstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var loanRepaymentKreditRatio = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopLoanRepaymentKreditRatio)).ToType<decimal>();
        var now = DateTimeOffset.UtcNow;
        borrowerProfile.KryptoBalance -= takeFromCrypto;
        lenderProfile.KryptoBalance += amount;
        loan.RepaidAmount += amount;
        loan.LastPaymentAt = now;

        var remaining = loan.PayoutAmount - amount;
        if (remaining <= 0)
        {
            loan.PayoutAmount = 0m;
            loan.State = LoanState.Repaid;
            loan.ClosedAt = now;
            remaining = 0m;
        }
        else
        {
            loan.PayoutAmount = remaining;
        }

        borrowerProfile.StateData.KreditScore += amount * loanRepaymentKreditRatio;

        if (takeFromKasino > 0)
        {
            await ModifyGamblerBalanceInTxAsync(db, payer.Id, -takeFromKasino, TransactionSourceEventType.Loan, $"Loan repayment to {lenderProfile.User.KfUsername}", now, ct);
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await SendChatAsync(
            $"{payerUser.FormatUsername()} repaid {await amount.FormatKasinoCurrencyAsync()} to {lenderProfile.User.FormatUsername()}. {(remaining > 0 ? $"Still owed: {await remaining.FormatKasinoCurrencyAsync()}" : "Paid in full!")}",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ResetAllLoansAsync(CancellationToken ct = default)
    {
        var defaultKreditScore = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopDefaultKreditScore)).ToType<decimal>();

        await using var db = new ApplicationDbContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.KasinoShopLoans.ExecuteDeleteAsync(ct);
        var profiles = await db.KasinoShopProfiles.ToListAsync(ct);
        foreach (var profile in profiles)
        {
            NormalizeProfileStateData(profile);
            profile.StateData.KreditScore = defaultKreditScore;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task ApplySmashLoanDiscountAsync(ApplicationDbContext db, int borrowerProfileId, CancellationToken ct)
    {
        var loans = await db.KasinoShopLoans
            .Where(l => l.BorrowerId == borrowerProfileId &&
                        (l.State == LoanState.Active || l.State == LoanState.Delinquent || l.State == LoanState.Default))
            .ToListAsync(ct);

        foreach (var loan in loans)
        {
            if (loan.PayoutAmount > loan.Amount)
            {
                loan.PayoutAmount = loan.Amount;
            }
            else
            {
                loan.PayoutAmount *= 0.9m;
            }
        }
    }
}
