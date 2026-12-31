using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Settings;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services.KasinoShop;

public partial class KasinoShopService
{
    public async Task ProcessSponsorshipAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        string reply;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);

            if (profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
            {
                reply = $"{gambler.User.FormatUsername()}, you are already sponsored.";
            }
            else
            {
                profile.State |= KasinoShopProfileStateFlags.IsSponsored;
                await db.SaveChangesAsync(ct);
                reply = $"{gambler.User.FormatUsername()}, you are now sponsored! You can claim your bonus every day with !sponsor bonus";
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessSponsorshipEndAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);

            profile.State &= ~KasinoShopProfileStateFlags.IsSponsored;
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync($"{gambler.User.FormatUsername()}, you are no longer sponsored!", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessSponsorBonusAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var sponsorLevels = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopSponsorLevels)).JsonDeserialize<List<SponsorLevelSettingEntry>>() ?? [];

        string reply;
        var autoDelete = TimeSpan.FromSeconds(10);
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
            var now = DateTimeOffset.UtcNow;

            if (!profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
            {
                await tx.RollbackAsync(ct);
                reply = $"{gambler.User.FormatUsername()}, you aren't sponsored. Use !shop sponsorship first.";
            }
            else if (profile.StateData.LastSponsorBonus.HasValue && now - profile.StateData.LastSponsorBonus.Value < TimeSpan.FromDays(1))
            {
                await tx.RollbackAsync(ct);
                reply = $"{gambler.User.FormatUsername()}, you already claimed your bonus in the last 24 hours.";
            }
            else
            {
                var bonus = GetSponsorBonus(profile.StateData.SponsorXp, sponsorLevels);
                if (bonus <= 0)
                {
                    await tx.RollbackAsync(ct);
                    reply = $"{gambler.User.FormatUsername()}, no sponsor bonus is currently configured.";
                }
                else
                {
                    profile.StateData.StatTracker.TotalDeposited += bonus;
                    profile.StateData.SponsorWagerRequirement = (profile.StateData.SponsorWagerRequirement ?? 0m) + bonus;
                    profile.StateData.LastSponsorBonus = now;

                    var newBalance = await ModifyGamblerBalanceInTxAsync(db, gambler.Id, bonus, TransactionSourceEventType.Sponsorship, "Daily sponsor bonus", now, ct);
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);

                    reply = $"{gambler.User.FormatUsername()}, you claimed your sponsor bonus of {await bonus.FormatKasinoCurrencyAsync()}. Balance: {await newBalance.FormatKasinoCurrencyAsync()}. {FormatSponsorProgress(profile.StateData.SponsorXp, sponsorLevels)}";
                    autoDelete = TimeSpan.FromSeconds(15);
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: autoDelete);
    }

    public async Task<decimal> GetCurrentCrackPriceAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopCrackPrice,
            BuiltIn.Keys.KasinoShopSkinBuffs
        ]);
        var crackPrice = settings[BuiltIn.Keys.KasinoShopCrackPrice].ToType<decimal>();
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true);
        return CalculateCrackPrice(profile, crackPrice, skinBuffs, DateTimeOffset.UtcNow);
    }

    private static decimal CalculateCrackPrice(
        KasinoShopProfileDbModel profile,
        decimal crackPrice,
        Dictionary<string, SkinBuffSettingEntry> skinBuffs,
        DateTimeOffset now)
    {
        var tolerance = GetCrackTolerance(profile.StateData, now);
        var discount = GetSkinBonus(profile, profile.Assets, SkinBuff.CrackPrice, skinBuffs);
        return crackPrice * (tolerance + 1) * Math.Max(0m, 1m - discount);
    }

    public async Task PrintDrugMarketAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopCrackPrice,
            BuiltIn.Keys.KasinoShopSkinBuffs,
            BuiltIn.Keys.KasinoShopWeedPricePerHour,
            BuiltIn.Keys.KasinoShopWeedMaxHours,
            BuiltIn.Keys.KasinoShopPsychosisClearDays,
            BuiltIn.Keys.KasinoShopMaxWithdrawal,
            BuiltIn.Keys.KasinoShopWithdrawalPerTolerance,
            BuiltIn.Keys.KasinoShopWeedCalm
        ]);
        var baseCrackPrice = settings[BuiltIn.Keys.KasinoShopCrackPrice].ToType<decimal>();
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();
        var weedPricePerHour = settings[BuiltIn.Keys.KasinoShopWeedPricePerHour].ToType<decimal>();
        var weedMaxHours = settings[BuiltIn.Keys.KasinoShopWeedMaxHours].ToType<double>();
        var psychosisClearDays = settings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();
        var maxWithdrawal = settings[BuiltIn.Keys.KasinoShopMaxWithdrawal].ToType<decimal>();
        var withdrawalPerTolerance = settings[BuiltIn.Keys.KasinoShopWithdrawalPerTolerance].ToType<decimal>();
        var weedCalm = settings[BuiltIn.Keys.KasinoShopWeedCalm].ToType<double>();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true);
        var now = DateTimeOffset.UtcNow;

        if (InRehab(profile.StateData, now))
        {
            await SendRelapseOfferAsync(gambler, profile, baseCrackPrice, skinBuffs, now, ct);
            return;
        }

        var crackPrice = CalculateCrackPrice(profile, baseCrackPrice, skinBuffs, now);
        var lines = new List<string>
        {
            $"1. Crack: {await crackPrice.FormatKasinoCurrencyAsync()} per dose",
            $"2. Weed: {await weedPricePerHour.FormatKasinoCurrencyAsync()} per hour, up to {weedMaxHours} hours at once"
        };

        if (profile.StateData.FloorNugs > 0)
        {
            lines.Add($"3. Floor Nugs: {profile.StateData.FloorNugs}");
        }

        if (IsInWithdrawal(profile.StateData, psychosisClearDays, now))
        {
            var penalty = GetWithdrawalStrength(profile.StateData, maxWithdrawal, withdrawalPerTolerance, weedCalm, now);
            var recoveredAt = GetRecoveredAt(profile.StateData, psychosisClearDays, now);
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

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopCrackPrice,
            BuiltIn.Keys.KasinoShopCrackDurationMinutes,
            BuiltIn.Keys.KasinoShopCrackImageUrl,
            BuiltIn.Keys.KasinoShopWeedPricePerHour,
            BuiltIn.Keys.KasinoShopWeedMaxHours,
            BuiltIn.Keys.KasinoShopWeedNugMinutes,
            BuiltIn.Keys.KasinoShopWeedNugEarnIntervalMinutes,
            BuiltIn.Keys.KasinoShopPsychosisClearDays,
            BuiltIn.Keys.KasinoShopPsychosisSafeTolerance,
            BuiltIn.Keys.KasinoShopPsychosisChancePerDose,
            BuiltIn.Keys.KasinoShopSkinBuffs
        ]);
        var baseCrackPrice = settings[BuiltIn.Keys.KasinoShopCrackPrice].ToType<decimal>();
        var crackDurationMinutes = settings[BuiltIn.Keys.KasinoShopCrackDurationMinutes].ToType<double>();
        var crackImageUrl = settings[BuiltIn.Keys.KasinoShopCrackImageUrl].Value ?? "";
        var weedPricePerHour = settings[BuiltIn.Keys.KasinoShopWeedPricePerHour].ToType<decimal>();
        var weedMaxHours = settings[BuiltIn.Keys.KasinoShopWeedMaxHours].ToType<double>();
        var weedNugMinutes = settings[BuiltIn.Keys.KasinoShopWeedNugMinutes].ToType<double>();
        var weedNugEarnIntervalMinutes = settings[BuiltIn.Keys.KasinoShopWeedNugEarnIntervalMinutes].ToType<double>();
        var psychosisClearDays = settings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();
        var psychosisSafeTolerance = settings[BuiltIn.Keys.KasinoShopPsychosisSafeTolerance].ToType<int>();
        var psychosisChancePerDose = settings[BuiltIn.Keys.KasinoShopPsychosisChancePerDose].ToType<double>();
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        var messages = new List<string>();
        (string Text, string? DmText)? psychosisAnnouncement = null;
        var kfId = gambler.User.KfId;

        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true);
            kfId = profile.User.KfId;
            var now = DateTimeOffset.UtcNow;
            var sd = profile.StateData;
            var name = gambler.User.FormatUsername();

            if (InRehab(sd, now))
            {
                messages.Add($"{name}, you're in rehab, no drugs for another {FormatTimeLeft(sd.RehabUntil)}.");
            }
            else if (!drugNames.ContainsKey(drugType))
            {
                messages.Add($"{name}, invalid drug. 1 - crack, 2 - weed, 3 - floor nugs.");
            }
            else
            {
                var spendAmount = amount ?? drugType switch
                {
                    1 => CalculateCrackPrice(profile, baseCrackPrice, skinBuffs, now),
                    2 => weedPricePerHour,
                    3 => 1m,
                    _ => 0m
                };

                if (drugType == 3 && spendAmount < 1)
                {
                    messages.Add($"{name}, you must smoke at least 1 floor nug.");
                }
                else if (spendAmount <= 0)
                {
                    messages.Add($"{name}, you have to spend money to buy drugs.");
                }
                else if (drugType != 3 && profile.KryptoBalance < spendAmount)
                {
                    var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
                    messages.Add($"{name}, you can't afford to buy {await spendAmount.FormatKasinoCurrencyAsync()} worth of {drugNames[drugType]}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}");
                }
                else if (drugType == 3 && sd.FloorNugs <= 0)
                {
                    messages.Add($"{name}, you have no floor nugs.");
                }
                else
                {
                    if (drugType == 3 && sd.FloorNugs < spendAmount)
                    {
                        messages.Add($"{name}, you only have {sd.FloorNugs} floor nugs, so that's all you could smoke right now.");
                        spendAmount = sd.FloorNugs;
                    }

                    var exceedsWeedMax = false;
                    if (drugType is 2 or 3)
                    {
                        var hoursLeft = IsWeeded(sd, now) ? Math.Max(0, (sd.WeedBuffEnds!.Value - now).TotalHours) : 0;
                        var newHours = drugType == 2
                            ? (weedPricePerHour > 0 ? (double)(spendAmount / weedPricePerHour) : 0)
                            : (int)spendAmount * weedNugMinutes / 60.0;

                        if (hoursLeft + newHours > weedMaxHours)
                        {
                            exceedsWeedMax = true;
                            messages.Add($"{name}, you can only have {weedMaxHours} hours of weed going at once. You have {FormatTime(TimeSpan.FromHours(hoursLeft))} left.");
                        }
                    }

                    if (!exceedsWeedMax)
                    {
                        if (drugType == 1 && HasSoberChip(sd, now))
                        {
                            LoseSoberChip(sd);
                            messages.Add($"{name} lost their sober chip.");
                        }

                        if (drugType is 1 or 2)
                        {
                            profile.KryptoBalance -= spendAmount;
                        }

                        var announcePsychosis = false;
                        if (drugType == 1)
                        {
                            var imgTag = string.IsNullOrWhiteSpace(crackImageUrl) ? "" : $"[br][img]{crackImageUrl}[/img]";
                            messages.Add($"Strange lights and puffs of smoke can be seen around the corner next to {name}'s vacant desk.{imgTag}");
                            SmokeCrack(profile, profile.Assets, skinBuffs, crackDurationMinutes, psychosisClearDays, psychosisSafeTolerance, psychosisChancePerDose, now);
                            announcePsychosis = IsPsychotic(sd, psychosisClearDays, now);
                        }
                        else if (drugType == 2)
                        {
                            var buffLength = TimeSpan.FromHours(weedPricePerHour > 0 ? (double)(spendAmount / weedPricePerHour) : 0);
                            var voicesNote = IsPsychotic(sd, psychosisClearDays, now) ? " The voices get a little quieter." : "";
                            messages.Add($"{name} is smoking weed.{voicesNote}");
                            SmokeWeed(profile, profile.Assets, skinBuffs, buffLength, now);
                            if (weedNugEarnIntervalMinutes > 0 && buffLength.TotalMinutes > weedNugEarnIntervalMinutes)
                            {
                                sd.FloorNugs += (int)(buffLength.TotalMinutes / weedNugEarnIntervalMinutes);
                            }
                        }
                        else
                        {
                            var nugCount = (int)spendAmount;
                            sd.FloorNugs = Math.Max(0, sd.FloorNugs - nugCount);
                            messages.Add($"{name} is smoking dank floor nugs.");
                            SmokeWeed(profile, profile.Assets, skinBuffs, TimeSpan.FromMinutes(weedNugMinutes * nugCount), now);
                        }

                        SyncProfileStateFlags(profile, psychosisClearDays, now);
                        if (announcePsychosis)
                        {
                            psychosisAnnouncement = await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, now, sendImmediately: false, ct);
                        }
                        await db.SaveChangesAsync(ct);
                    }
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        foreach (var msg in messages)
        {
            await SendChatAsync(msg, autoDeleteAfter: TimeSpan.FromSeconds(10));
        }

        if (psychosisAnnouncement != null)
        {
            await SendRoomAsync(psychosisAnnouncement.Value.Text, autoDeleteAfter: TimeSpan.FromSeconds(10));
            if (!string.IsNullOrEmpty(psychosisAnnouncement.Value.DmText))
            {
                _ = SendPrivatelyAsync(kfId, psychosisAnnouncement.Value.DmText, ct);
            }
        }
    }

    public async Task ProcessRehabAsync(GamblerDbModel gambler, bool confirm, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopPsychosisClearDays,
            BuiltIn.Keys.KasinoShopMinRehabDays,
            BuiltIn.Keys.KasinoShopRehabDaysPerDose,
            BuiltIn.Keys.KasinoShopPsychosisRehabDays,
            BuiltIn.Keys.KasinoShopMinRehabPrice,
            BuiltIn.Keys.KasinoShopRehabNetWorthPercent,
            BuiltIn.Keys.KasinoShopApologyTourXpShare,
            BuiltIn.Keys.KasinoShopSkinBuffs
        ]);
        var psychosisClearDays = settings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();
        var minRehabDays = settings[BuiltIn.Keys.KasinoShopMinRehabDays].ToType<double>();
        var rehabDaysPerDose = settings[BuiltIn.Keys.KasinoShopRehabDaysPerDose].ToType<double>();
        var psychosisRehabDays = settings[BuiltIn.Keys.KasinoShopPsychosisRehabDays].ToType<double>();
        var minRehabPrice = settings[BuiltIn.Keys.KasinoShopMinRehabPrice].ToType<decimal>();
        var rehabNetWorthPercent = settings[BuiltIn.Keys.KasinoShopRehabNetWorthPercent].ToType<decimal>();
        var apologyTourXpShare = settings[BuiltIn.Keys.KasinoShopApologyTourXpShare].ToType<decimal>();
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        string reply;
        var autoDelete = TimeSpan.FromSeconds(10);
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
            var now = DateTimeOffset.UtcNow;
            var sd = profile.StateData;
            var name = gambler.User.FormatUsername();

            if (InRehab(sd, now))
            {
                reply = $"{name}, you have {FormatTimeLeft(sd.RehabUntil)} of rehab left.";
            }
            else
            {
                var tolerance = GetCrackTolerance(sd, now);
                var psychotic = IsPsychotic(sd, psychosisClearDays, now);
                if (tolerance == 0 && !psychotic)
                {
                    var clean = HasSoberChip(sd, now) ? $" You've been clean for {DaysSober(sd, now)} days." : "";
                    reply = $"{name}, you don't need rehab.{clean}";
                }
                else
                {
                    var trackedBalance = await db.Gamblers
                        .Where(g => g.Id == gambler.Id)
                        .Select(g => g.Balance)
                        .FirstOrDefaultAsync(ct);
                    var netWorth = await CalculateNetWorthAsync(db, profile, trackedBalance, now, ct);
                    var discount = GetSkinBonus(profile, profile.Assets, SkinBuff.RehabPrice, skinBuffs);
                    var price = Math.Max(minRehabPrice, Math.Round(netWorth * rehabNetWorthPercent * Math.Max(0m, 1m - discount), 2));
                    var rehabLength = GetRehabLength(sd, psychosisClearDays, minRehabDays, rehabDaysPerDose, psychosisRehabDays, now);
                    var lengthText = FormatTime(rehabLength);

                    if (!confirm)
                    {
                        await db.SaveChangesAsync(ct);
                        var psychosisText = psychotic ? " and your psychosis" : "";
                        var apology = profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored) && sd.SponsorXpLost > 0
                            ? $" We will give back {sd.SponsorXpLost * apologyTourXpShare:N0} XP upon completion of rehab."
                            : "";
                        reply = $"{name}, you need {lengthText} of rehab for {await price.FormatKasinoCurrencyAsync()}. No drugs until it's over. Finishing it clears your tolerance of {tolerance}{psychosisText}. {apology} Quitting on your own would take {FormatTimeLeft(GetRecoveredAt(sd, psychosisClearDays, now))}. !shop rehab confirm to check in.";
                        autoDelete = TimeSpan.FromSeconds(20);
                    }
                    else if (profile.KryptoBalance < price)
                    {
                        await db.SaveChangesAsync(ct);
                        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
                        reply = $"{name}, you don't have enough krypto for rehab, it costs {await price.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
                    }
                    else
                    {
                        profile.KryptoBalance -= price;
                        EnterRehab(sd, rehabLength, now);
                        SyncProfileStateFlags(profile, psychosisClearDays, now);
                        await db.SaveChangesAsync(ct);

                        reply = $"{name} checked into rehab for {lengthText}. It cost {await price.FormatKasinoCurrencyAsync()}.";
                    }
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: autoDelete);
    }

    public async Task<decimal> GetRelapsePriceAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopCrackPrice,
            BuiltIn.Keys.KasinoShopRelapsePriceMultiplier,
            BuiltIn.Keys.KasinoShopSkinBuffs
        ]);
        var crackPrice = settings[BuiltIn.Keys.KasinoShopCrackPrice].ToType<decimal>();
        var relapsePriceMultiplier = settings[BuiltIn.Keys.KasinoShopRelapsePriceMultiplier].ToType<decimal>();
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true);
        return CalculateRelapsePrice(profile, crackPrice, relapsePriceMultiplier, skinBuffs, DateTimeOffset.UtcNow);
    }

    private static decimal CalculateRelapsePrice(
        KasinoShopProfileDbModel profile,
        decimal baseCrackPrice,
        decimal relapsePriceMultiplier,
        Dictionary<string, SkinBuffSettingEntry> skinBuffs,
        DateTimeOffset now)
    {
        var crackPrice = CalculateCrackPrice(profile, baseCrackPrice, skinBuffs, now);
        var discount = GetSkinBonus(profile, profile.Assets, SkinBuff.RelapsePrice, skinBuffs);
        return crackPrice * relapsePriceMultiplier * Math.Max(0m, 1m - discount);
    }

    private async Task SendRelapseOfferAsync(
        GamblerDbModel gambler,
        KasinoShopProfileDbModel profile,
        decimal baseCrackPrice,
        Dictionary<string, SkinBuffSettingEntry> skinBuffs,
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var allowRelapse = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopAllowRelapse)).ToBoolean();
        string offer = "";
        if (allowRelapse)
        {
            var relapsePriceMultiplier = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopRelapsePriceMultiplier)).ToType<decimal>();
            offer = $" Mr. Christmas will meet you out back for {await CalculateRelapsePrice(profile, baseCrackPrice, relapsePriceMultiplier, skinBuffs, now).FormatKasinoCurrencyAsync()}, but you'll get kicked out. !call derrick confirm";
        }
        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, you're in rehab for another {FormatTimeLeft(profile.StateData.RehabUntil)}.{offer}",
            autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessRelapseAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopAllowRelapse,
            BuiltIn.Keys.KasinoShopCrackPrice,
            BuiltIn.Keys.KasinoShopCrackDurationMinutes,
            BuiltIn.Keys.KasinoShopRelapsePriceMultiplier,
            BuiltIn.Keys.KasinoShopPsychosisClearDays,
            BuiltIn.Keys.KasinoShopPsychosisSafeTolerance,
            BuiltIn.Keys.KasinoShopPsychosisChancePerDose,
            BuiltIn.Keys.KasinoShopSkinBuffs
        ]);
        var allowRelapse = settings[BuiltIn.Keys.KasinoShopAllowRelapse].ToBoolean();
        var baseCrackPrice = settings[BuiltIn.Keys.KasinoShopCrackPrice].ToType<decimal>();
        var crackDurationMinutes = settings[BuiltIn.Keys.KasinoShopCrackDurationMinutes].ToType<double>();
        var relapsePriceMultiplier = settings[BuiltIn.Keys.KasinoShopRelapsePriceMultiplier].ToType<decimal>();
        var psychosisClearDays = settings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();
        var psychosisSafeTolerance = settings[BuiltIn.Keys.KasinoShopPsychosisSafeTolerance].ToType<int>();
        var psychosisChancePerDose = settings[BuiltIn.Keys.KasinoShopPsychosisChancePerDose].ToType<double>();
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        var showMarket = false;
        string? reply = null;
        (string Text, string? DmText)? psychosisAnnouncement = null;
        var kfId = gambler.User.KfId;

        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true);
            kfId = profile.User.KfId;
            var now = DateTimeOffset.UtcNow;

            if (!InRehab(profile.StateData, now) || !allowRelapse)
            {
                showMarket = true;
            }
            else
            {
                var price = CalculateRelapsePrice(profile, baseCrackPrice, relapsePriceMultiplier, skinBuffs, now);
                if (profile.KryptoBalance < price)
                {
                    var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
                    reply = $"{gambler.User.FormatUsername()}, Mr. Christmas wants {await price.FormatKasinoCurrencyAsync()} up front. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
                }
                else
                {
                    profile.KryptoBalance -= price;
                    profile.StateData.RehabUntil = null;
                    SmokeCrack(profile, profile.Assets, skinBuffs, crackDurationMinutes, psychosisClearDays, psychosisSafeTolerance, psychosisChancePerDose, now);
                    SyncProfileStateFlags(profile, psychosisClearDays, now);

                    reply = $"{gambler.User.FormatUsername()} got kicked out of rehab after being caught in the alley with Mr. Christmas.";

                    if (IsPsychotic(profile.StateData, psychosisClearDays, now))
                    {
                        psychosisAnnouncement = await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, now, sendImmediately: false, ct);
                    }
                    await db.SaveChangesAsync(ct);
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        if (showMarket)
        {
            await PrintDrugMarketAsync(gambler, ct);
            return;
        }

        if (reply != null)
        {
            await SendChatAsync(reply, autoDeleteAfter: TimeSpan.FromSeconds(10));
        }

        if (psychosisAnnouncement != null)
        {
            await SendRoomAsync(psychosisAnnouncement.Value.Text, autoDeleteAfter: TimeSpan.FromSeconds(10));
            if (!string.IsNullOrEmpty(psychosisAnnouncement.Value.DmText))
            {
                _ = SendPrivatelyAsync(kfId, psychosisAnnouncement.Value.DmText, ct);
            }
        }
    }

    public async Task CheckPsychosisAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var psychosisClearDays = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopPsychosisClearDays)).ToType<double>();

        var isPsychotic = false;
        (string Text, string? DmText)? psychosisAnnouncement = null;
        var kfId = gambler.User.KfId;

        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true);
            kfId = profile.User.KfId;
            var now = DateTimeOffset.UtcNow;

            if (IsPsychotic(profile.StateData, psychosisClearDays, now))
            {
                isPsychotic = true;
                psychosisAnnouncement = await AnnouncePsychosisAsync(db, profile, gambler.User.KfUsername, now, sendImmediately: false, ct);
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        if (isPsychotic)
        {
            if (psychosisAnnouncement != null)
            {
                await SendRoomAsync(psychosisAnnouncement.Value.Text, autoDeleteAfter: TimeSpan.FromSeconds(10));
                if (!string.IsNullOrEmpty(psychosisAnnouncement.Value.DmText))
                {
                    _ = SendPrivatelyAsync(kfId, psychosisAnnouncement.Value.DmText, ct);
                }
            }
        }
        else
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you are not psychotic.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        }
    }

    private static bool SmokeCrack(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        Dictionary<string, SkinBuffSettingEntry> skinBuffs,
        double crackDurationMinutes,
        double psychosisClearDays,
        int psychosisSafeTolerance,
        double psychosisChancePerDose,
        DateTimeOffset now)
    {
        var sd = profile.StateData;
        var stacking = IsCracked(sd, now);
        var wasPsychotic = IsPsychotic(sd, psychosisClearDays, now);

        if (!wasPsychotic) sd.PsychosisSince = null;
        sd.SavedTolerance = GetCrackTolerance(sd, now) + 1;
        sd.CrackCounter++;
        sd.CrackHighDoses = stacking ? sd.CrackHighDoses + 1 : 1;
        sd.CrackBuffEnds = (stacking ? sd.CrackBuffEnds!.Value : now) + TimeSpan.FromMinutes(crackDurationMinutes);
        sd.LastSmokedCrack = now;

        if (wasPsychotic) return false;
        if (Random.Shared.NextDouble() >= (sd.SavedTolerance - psychosisSafeTolerance) * psychosisChancePerDose)
            return false;

        sd.PsychosisSince = now;
        sd.PsychosisFlips = 0;
        sd.PsychosisUsualBet = 0m;
        sd.PsychosisBaited = false;
        StartPsychosisStreak(profile, assets, skinBuffs, high: false);
        return true;
    }

    private static void SmokeWeed(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        Dictionary<string, SkinBuffSettingEntry> skinBuffs,
        TimeSpan buffLength,
        DateTimeOffset now)
    {
        var sd = profile.StateData;
        var bonus = (double)GetSkinBonus(profile, assets, SkinBuff.WeedLength, skinBuffs);
        var start = IsWeeded(sd, now) ? sd.WeedBuffEnds!.Value : now;
        sd.WeedBuffEnds = start + buffLength * (1.0 + bonus);
    }

    private static void EnterRehab(KasinoShopProfileStateDataModel sd, TimeSpan length, DateTimeOffset now)
    {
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

    private static async Task<bool> RollPsychosisAsync(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        Dictionary<string, SkinBuffSettingEntry> skinBuffs,
        decimal wager,
        double psychosisClearDays,
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var sd = profile.StateData;
        if (!IsPsychotic(sd, psychosisClearDays, now)) return false;

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopPsychosisTinyBetRatio,
            BuiltIn.Keys.KasinoShopPsychosisUsualBetSpeed,
            BuiltIn.Keys.KasinoShopPsychosisHighFlipChance,
            BuiltIn.Keys.KasinoShopPsychosisStartLowFlipChance,
            BuiltIn.Keys.KasinoShopPsychosisLowFlipLossPerDay,
            BuiltIn.Keys.KasinoShopPsychosisMinLowFlipChance,
            BuiltIn.Keys.KasinoShopPsychosisMinPatience,
            BuiltIn.Keys.KasinoShopPsychosisMaxPatience,
            BuiltIn.Keys.KasinoShopPsychosisMaxBait,
            BuiltIn.Keys.KasinoShopPsychosisBaitPerBet
        ]);
        var tinyBetRatio = settings[BuiltIn.Keys.KasinoShopPsychosisTinyBetRatio].ToType<decimal>();
        var usualBetSpeed = settings[BuiltIn.Keys.KasinoShopPsychosisUsualBetSpeed].ToType<decimal>();
        var highFlipChance = settings[BuiltIn.Keys.KasinoShopPsychosisHighFlipChance].ToType<double>();
        var startLowFlipChance = settings[BuiltIn.Keys.KasinoShopPsychosisStartLowFlipChance].ToType<double>();
        var lowFlipLossPerDay = settings[BuiltIn.Keys.KasinoShopPsychosisLowFlipLossPerDay].ToType<double>();
        var minLowFlipChance = settings[BuiltIn.Keys.KasinoShopPsychosisMinLowFlipChance].ToType<double>();
        var minPatience = settings[BuiltIn.Keys.KasinoShopPsychosisMinPatience].ToType<double>();
        var maxPatience = settings[BuiltIn.Keys.KasinoShopPsychosisMaxPatience].ToType<double>();
        var maxBait = settings[BuiltIn.Keys.KasinoShopPsychosisMaxBait].ToType<double>();
        var baitPerBet = settings[BuiltIn.Keys.KasinoShopPsychosisBaitPerBet].ToType<double>();

        var flipped = false;
        if (!sd.PsychosisHigh)
        {
            sd.PsychosisTinyBets = wager <= sd.PsychosisUsualBet * tinyBetRatio ? sd.PsychosisTinyBets + 1 : 0;
            sd.PsychosisUsualBet += (wager - sd.PsychosisUsualBet) * usualBetSpeed;
        }

        sd.PsychosisStreakLeft--;
        var flipChance = sd.PsychosisHigh
            ? highFlipChance
            : GetPsychosisLowFlipChance(sd, startLowFlipChance, lowFlipLossPerDay, minLowFlipChance, now);
        if (sd.PsychosisStreakLeft <= 0 && Random.Shared.NextDouble() < flipChance)
        {
            sd.PsychosisFlips++;
            StartPsychosisStreak(profile, assets, skinBuffs, !sd.PsychosisHigh);
            flipped = true;
        }

        sd.PsychosisPatience = (decimal)(minPatience + Random.Shared.NextDouble() * (maxPatience - minPatience));
        sd.PsychosisBaited = Random.Shared.NextDouble() < Math.Min(maxBait, sd.PsychosisTinyBets * baitPerBet);
        return flipped;
    }

    private static void StartPsychosisStreak(
        KasinoShopProfileDbModel profile,
        IEnumerable<KasinoShopProfileAssetDbModel> assets,
        Dictionary<string, SkinBuffSettingEntry> skinBuffs,
        bool high)
    {
        var sd = profile.StateData;
        sd.PsychosisHigh = high;
        sd.PsychosisStreakLeft = high
            ? Random.Shared.Next(3, 6) + (int)GetSkinBonus(profile, assets, SkinBuff.HighStreak, skinBuffs)
            : Random.Shared.Next(3, 11);
        sd.PsychosisTinyBets = 0;
    }

    private async Task<(string Text, string? DmText)?> AnnouncePsychosisAsync(
        ApplicationDbContext db,
        KasinoShopProfileDbModel profile,
        string rawUsername,
        DateTimeOffset now,
        bool sendImmediately = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopPsychosisSayings,
            BuiltIn.Keys.KasinoShopPsychosisClearDays
        ]);
        var psychosisSayings = settings[BuiltIn.Keys.KasinoShopPsychosisSayings].JsonDeserialize<List<string>>() ?? [];
        var psychosisClearDays = settings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();

        if (psychosisSayings.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return null;
        }

        var formatted = profile.User.FormatUsername();
        var assetQuote = GetMostExpensiveAsset(profile.Assets)?.Name ?? "Yeezys";
        var template = psychosisSayings[Random.Shared.Next(psychosisSayings.Count)];
        var text = template
            .Replace("{name}", rawUsername)
            .Replace("{nameUpper}", rawUsername.ToUpperInvariant())
            .Replace("{formatted}", formatted)
            .Replace("{assetQuote}", assetQuote);

        profile.StateData.LastPsychosisAnnounced = now;
        var dmText = await BadPressAsync(profile, now, ct);
        SyncProfileStateFlags(profile, psychosisClearDays, now);
        await db.SaveChangesAsync(ct);

        if (sendImmediately)
        {
            await SendRoomAsync(text, autoDeleteAfter: TimeSpan.FromSeconds(10));
            if (!string.IsNullOrEmpty(dmText))
            {
                _ = SendPrivatelyAsync(profile.User.KfId, dmText, ct);
            }
        }

        return (text, dmText);
    }

    private async Task<string?> BadPressAsync(KasinoShopProfileDbModel profile, DateTimeOffset now, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var sd = profile.StateData;
        if (sd.SponsorXp <= 0) return null;

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopBadPressCooldownHours,
            BuiltIn.Keys.KasinoShopBadPressXpLoss,
            BuiltIn.Keys.KasinoShopSponsorLevels,
            BuiltIn.Keys.KasinoShopSkinBuffs
        ]);
        var badPressCooldownHours = settings[BuiltIn.Keys.KasinoShopBadPressCooldownHours].ToType<double>();
        if (sd.LastBadPress.HasValue && now - sd.LastBadPress.Value < TimeSpan.FromHours(badPressCooldownHours))
            return null;

        var badPressXpLoss = settings[BuiltIn.Keys.KasinoShopBadPressXpLoss].ToType<decimal>();
        var sponsorLevels = settings[BuiltIn.Keys.KasinoShopSponsorLevels].JsonDeserialize<List<SponsorLevelSettingEntry>>() ?? [];
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        sd.LastBadPress = now;
        var oldLevel = GetSponsorLevel(sd.SponsorXp, sponsorLevels);
        var discount = GetSkinBonus(profile, profile.Assets, SkinBuff.BadPress, skinBuffs);
        var lost = sd.SponsorXp * badPressXpLoss * Math.Max(0m, 1m - discount);
        sd.SponsorXp -= lost;
        sd.SponsorXpLost += lost;

        if (!profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored))
            return null;

        var newLevel = GetSponsorLevel(sd.SponsorXp, sponsorLevels);
        var dropped = newLevel < oldLevel ? $" You got dropped to sponsor level {newLevel}." : "";
        return $"We saw that. For this transgression, you lost {lost:N0} sponsor XP.{dropped}";
    }

    private async Task<string?> ApologyTourAsync(KasinoShopProfileDbModel profile, DateTimeOffset now, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var sd = profile.StateData;
        if (!HasSoberChip(sd, now) || !profile.State.HasFlag(KasinoShopProfileStateFlags.IsSponsored) || sd.SponsorXpLost <= 0)
            return null;

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopSponsorLevels,
            BuiltIn.Keys.KasinoShopApologyTourXpShare
        ]);
        var sponsorLevels = settings[BuiltIn.Keys.KasinoShopSponsorLevels].JsonDeserialize<List<SponsorLevelSettingEntry>>() ?? [];
        var apologyTourXpShare = settings[BuiltIn.Keys.KasinoShopApologyTourXpShare].ToType<decimal>();

        var oldLevel = GetSponsorLevel(sd.SponsorXp, sponsorLevels);
        var forgiven = sd.SponsorXpLost * apologyTourXpShare;
        sd.SponsorXp += forgiven;
        sd.SponsorXpLost = 0m;
        var newLevel = GetSponsorLevel(sd.SponsorXp, sponsorLevels);
        var back = newLevel > oldLevel ? $" They're back up to sponsor level {newLevel}." : "";
        return $"{profile.User.FormatUsername()} finished rehab and is really sorry for everything they said about the Kasino. We forgave them and gave back {forgiven:N0} sponsor XP.{back}";
    }

    private async Task SendWhisperAsync(KasinoShopProfileDbModel profile, decimal net, DateTimeOffset now, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopPsychosisDeepDays,
            BuiltIn.Keys.KasinoShopWhisperStartChance,
            BuiltIn.Keys.KasinoShopWhisperDeepChance,
            BuiltIn.Keys.KasinoShopWeedCalm,
            BuiltIn.Keys.KasinoShopSkinBuffs,
            BuiltIn.Keys.KasinoShopWhisperDarkest,
            BuiltIn.Keys.KasinoShopWhisperStartSinister,
            BuiltIn.Keys.KasinoShopWhisperDeepSinister,
            BuiltIn.Keys.KasinoShopDarkestWhispers,
            BuiltIn.Keys.KasinoShopSinisterWhispers,
            BuiltIn.Keys.KasinoShopNextBetWhispers
        ]);
        var psychosisDeepDays = settings[BuiltIn.Keys.KasinoShopPsychosisDeepDays].ToType<double>();
        var whisperStartChance = settings[BuiltIn.Keys.KasinoShopWhisperStartChance].ToType<double>();
        var whisperDeepChance = settings[BuiltIn.Keys.KasinoShopWhisperDeepChance].ToType<double>();
        var weedCalm = settings[BuiltIn.Keys.KasinoShopWeedCalm].ToType<double>();
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        var sd = profile.StateData;
        var depth = GetPsychosisDepth(sd, psychosisDeepDays, now);
        var chance = whisperStartChance + (whisperDeepChance - whisperStartChance) * depth;
        if (IsWeeded(sd, now)) chance *= weedCalm;
        chance *= Math.Max(0.0, 1.0 - (double)GetSkinBonus(profile, profile.Assets, SkinBuff.Calm, skinBuffs));

        if (Random.Shared.NextDouble() >= chance) return;

        var whisperDarkest = settings[BuiltIn.Keys.KasinoShopWhisperDarkest].ToType<double>();
        var whisperStartSinister = settings[BuiltIn.Keys.KasinoShopWhisperStartSinister].ToType<double>();
        var whisperDeepSinister = settings[BuiltIn.Keys.KasinoShopWhisperDeepSinister].ToType<double>();
        var darkestWhispers = settings[BuiltIn.Keys.KasinoShopDarkestWhispers].JsonDeserialize<List<WhisperSettingEntry>>() ?? [];
        var sinisterWhispers = settings[BuiltIn.Keys.KasinoShopSinisterWhispers].JsonDeserialize<List<WhisperSettingEntry>>() ?? [];
        var nextBetWhispers = settings[BuiltIn.Keys.KasinoShopNextBetWhispers].JsonDeserialize<List<WhisperSettingEntry>>() ?? [];

        var roll = Random.Shared.NextDouble();
        List<WhisperSettingEntry> pool;
        if (depth >= 1.0 && roll < whisperDarkest && darkestWhispers.Count > 0)
        {
            pool = darkestWhispers;
        }
        else if (roll < whisperStartSinister + (whisperDeepSinister - whisperStartSinister) * depth && sinisterWhispers.Count > 0)
        {
            pool = sinisterWhispers;
        }
        else
        {
            pool = nextBetWhispers;
        }

        bool? won = net > 0 ? true : net < 0 ? false : null;
        var fitting = pool.Where(w => w.OnWin == null || w.OnWin == won).ToList();
        if (fitting.Count == 0) return;

        _ = SendPrivatelyAsync(profile.User.KfId, fitting[Random.Shared.Next(fitting.Count)].Text, ct);
    }
}
