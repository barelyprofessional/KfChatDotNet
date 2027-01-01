using System.Text.Json;
using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Settings;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services.KasinoShop;

public partial class KasinoShopService
{
    private static readonly Cars[] CarMenuOrder = [Cars.Civic, Cars.Audi, Cars.Bentley, Cars.Bmw];

    private static CarExtraData? GetCarExtra(KasinoShopProfileAssetDbModel asset)
    {
        if (string.IsNullOrEmpty(asset.Extra)) return null;
        return JsonSerializer.Deserialize<CarExtraData>(asset.Extra);
    }

    private static void SetCarExtra(KasinoShopProfileAssetDbModel asset, CarExtraData extra)
    {
        asset.Extra = JsonSerializer.Serialize(extra);
        asset.AssetSubType = (int)extra.CarType;
        if (extra.IsAtWork) asset.State |= KasinoShopProfileAssetState.IsAtWork;
        else asset.State &= ~KasinoShopProfileAssetState.IsAtWork;
    }

    private static SkinExtraData? GetSkinExtra(KasinoShopProfileAssetDbModel asset)
    {
        if (string.IsNullOrEmpty(asset.Extra)) return null;
        return JsonSerializer.Deserialize<SkinExtraData>(asset.Extra);
    }

    private static void SetSkinExtra(KasinoShopProfileAssetDbModel asset, SkinExtraData extra)
        => asset.Extra = JsonSerializer.Serialize(extra);

    private static ShoeExtraData? GetShoeExtra(KasinoShopProfileAssetDbModel asset)
    {
        if (string.IsNullOrEmpty(asset.Extra)) return null;
        return JsonSerializer.Deserialize<ShoeExtraData>(asset.Extra);
    }

    private static void SetShoeExtra(KasinoShopProfileAssetDbModel asset, ShoeExtraData extra)
    {
        asset.Extra = JsonSerializer.Serialize(extra);
        if (asset.Investment != null) asset.Investment.InvestmentSubType = (int)extra.Brand;
    }

    private static SmashableExtraData? GetSmashableExtra(KasinoShopProfileAssetDbModel asset)
    {
        if (string.IsNullOrEmpty(asset.Extra)) return null;
        return JsonSerializer.Deserialize<SmashableExtraData>(asset.Extra);
    }

    private static void SetSmashableExtra(KasinoShopProfileAssetDbModel asset, SmashableExtraData extra)
    {
        asset.Extra = JsonSerializer.Serialize(extra);
        asset.AssetSubType = (int)extra.SmashableType;
    }

    private static void AddValueChangeReport(
        ApplicationDbContext db,
        KasinoShopProfileAssetDbModel asset,
        decimal effect,
        decimal percentPoints,
        DateTimeOffset time,
        int maxValueChangeReports,
        string description = "")
    {
        var report = new KasinoShopProfileAssetValueChangeDbModel
        {
            AssetId = asset.Id,
            Asset = asset,
            ValueChangeEffect = effect,
            ValueChangePercent = percentPoints,
            Time = time,
            TimeUnixEpochSeconds = time.ToUnixTimeSeconds(),
            Description = description
        };
        asset.ValueChangeReports.Add(report);
        db.KasinoShopAssetValueChanges.Add(report);

        TrimValueChangeReports(db, asset, maxValueChangeReports);
    }

    private static async Task ApplyPendingInterestAndTaxesAsync(
        ApplicationDbContext db,
        KasinoShopProfileAssetDbModel asset,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var maxValueChangeReports = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopMaxValueChangeReports)).ToType<int>();
        var inv = asset.Investment;
        if (asset.AssetType != AssetType.Investment || inv == null)
        {
            TrimValueChangeReports(db, asset, maxValueChangeReports);
            return;
        }

        var taxSettings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopHouseTaxIntervalDays,
            BuiltIn.Keys.KasinoShopHouseTaxRate,
            BuiltIn.Keys.KasinoShopHouseForeclosureRatio
        ]);
        var houseTaxIntervalDays = taxSettings[BuiltIn.Keys.KasinoShopHouseTaxIntervalDays].ToType<double>();
        var houseTaxRate = taxSettings[BuiltIn.Keys.KasinoShopHouseTaxRate].ToType<decimal>();
        var houseForeclosureRatio = taxSettings[BuiltIn.Keys.KasinoShopHouseForeclosureRatio].ToType<decimal>();

        if (inv.InvestmentType == InvestmentType.House && houseTaxIntervalDays > 0)
        {
            var taxInterval = TimeSpan.FromDays(houseTaxIntervalDays);
            var lastTax = inv.LastTaxDayCalculated ?? asset.Acquired;
            while (now - lastTax > taxInterval)
            {
                inv.TaxesOwed += asset.CurrentValue * houseTaxRate;
                lastTax += taxInterval;
            }
            inv.LastTaxDayCalculated = lastTax;
        }

        var days = (now - inv.LastInterestCalculation).Days;
        if (days > 0)
        {
            var min = (double)inv.InterestRangeMin;
            var max = (double)inv.InterestRangeMax;
            var span = max - min;

            for (var i = 0; i < days; i++)
            {
                var roll = Random.Shared.NextDouble() * span + min;
                var oldValue = asset.CurrentValue;
                asset.CurrentValue *= (decimal)(1.0 + roll);
                inv.LastInterestCalculation = inv.LastInterestCalculation.AddDays(1);
                AddValueChangeReport(
                    db,
                    asset,
                    asset.CurrentValue - oldValue,
                    (decimal)roll * 100m,
                    inv.LastInterestCalculation,
                    maxValueChangeReports,
                    "Daily interest");
            }
        }

        var inForeclosure = inv.InvestmentType == InvestmentType.House &&
                            inv.TaxesOwed > asset.CurrentValue * houseForeclosureRatio;
        inv.InForeclosure = inForeclosure;
        if (inForeclosure) asset.State |= KasinoShopProfileAssetState.IsInForeclosure;
        else asset.State &= ~KasinoShopProfileAssetState.IsInForeclosure;

        TrimValueChangeReports(db, asset, maxValueChangeReports);
    }

    private static void TrimValueChangeReports(ApplicationDbContext db, KasinoShopProfileAssetDbModel asset, int maxValueChangeReports)
    {
        var maxReports = Math.Max(1, maxValueChangeReports);
        if (asset.ValueChangeReports.Count <= maxReports) return;

        var excess = asset.ValueChangeReports
            .OrderBy(r => r.TimeUnixEpochSeconds)
            .ThenBy(r => r.Id)
            .Take(asset.ValueChangeReports.Count - maxReports)
            .ToList();
        foreach (var old in excess)
        {
            asset.ValueChangeReports.Remove(old);
            if (old.Id == 0) db.Entry(old).State = EntityState.Detached;
            else db.KasinoShopAssetValueChanges.Remove(old);
        }
    }

    private static string FormatValueChangeReport(KasinoShopProfileAssetValueChangeDbModel? report, DateTimeOffset now)
    {
        if (report == null) return "";
        var symbol = "🔻";
        var color = "red";
        if (report.ValueChangeEffect >= 0)
        {
            symbol = "🔺";
            color = "lightgreen";
        }

        string timeString;
        if (now - report.Time > TimeSpan.FromDays(7))
            timeString = report.Time.ToString("g");
        else
            timeString = report.Time.ToString("f");

        return $"{symbol}[color={color}]${report.ValueChangeEffect:N2} KKK({report.ValueChangePercent:N2}%)[/color] {timeString}";
    }

    private static string FormatAsset(KasinoShopProfileAssetDbModel asset, decimal houseTaxWarnRatio, DateTimeOffset now)
    {
        var latestReport = asset.ValueChangeReports
            .OrderByDescending(r => r.TimeUnixEpochSeconds)
            .ThenByDescending(r => r.Id)
            .FirstOrDefault();
        var reportText = FormatValueChangeReport(latestReport, now);

        if (asset.AssetType == AssetType.Investment && asset.Investment != null)
        {
            var inv = asset.Investment;
            if (inv.InvestmentType == InvestmentType.Skin)
            {
                var skinRet = $"{asset.Name} (ID: {asset.Id}) worth ${asset.CurrentValue:N2} KKK";
                if (!string.IsNullOrEmpty(reportText))
                    skinRet += $" | {reportText}";
                return skinRet;
            }

            var ret = $"{asset.AssetType} {inv.InvestmentType}: {asset.Name}(ID: {asset.Id}) worth {asset.CurrentValue:N2}";
            if (!string.IsNullOrEmpty(reportText))
                ret += $" {reportText}";
            if (inv.TaxesOwed > 0)
                ret += $"[br] you have an unpaid tax bill of ${inv.TaxesOwed:N2} KKK.";
            if (inv.InvestmentType == InvestmentType.House && inv.TaxesOwed > asset.CurrentValue * houseTaxWarnRatio)
                ret += " The kasino will foreclose your house if you do not pay your property tax bill.";
            return ret;
        }

        if (asset.AssetType == AssetType.Smashable)
        {
            var smashRet = $"{asset.Name}(ID: {asset.Id}) worth ${asset.CurrentValue:N2} KKK";
            if (!string.IsNullOrEmpty(reportText))
                smashRet += $" {reportText}";
            return smashRet;
        }

        if (asset.AssetType == AssetType.Car)
        {
            var idPrefix = "";
            if (asset.Id != 0)
                idPrefix = $"(ID: {asset.Id}) ";
            return $"{idPrefix}{asset.AssetType} {asset.Name} worth ${asset.CurrentValue:N2} KKK";
        }

        return $"{asset.Name}(ID: {asset.Id}) worth ${asset.CurrentValue:N2} KKK";
    }

    private static string GetSkinBuffText(string tag, Dictionary<string, SkinBuffSettingEntry> skinBuffs)
    {
        if (!skinBuffs.TryGetValue(tag, out var b)) return "";
        var pcnt = $"{b.Amount * 100:0.##}%";
        return b.Buff switch
        {
            SkinBuff.WinRate => $"+{pcnt} win rate",
            SkinBuff.Rigged => $"win rate goes up or down {pcnt} every day",
            SkinBuff.SaleFee => $"{pcnt} lower sale fees",
            SkinBuff.CrackPrice => $"crack costs {pcnt} less",
            SkinBuff.WeedLength => $"weed lasts {pcnt} longer",
            SkinBuff.WorkPay => $"work pays {pcnt} more",
            SkinBuff.SponsorXp => $"+{pcnt} sponsor XP",
            SkinBuff.BadPress => $"bad press costs {pcnt} less XP",
            SkinBuff.RehabPrice => $"rehab costs {pcnt} less",
            SkinBuff.HighStreak => $"psychosis high streaks last {b.Amount:0} bet longer",
            SkinBuff.Calm => $"{pcnt} fewer whispers, quotes and smashes during psychosis",
            SkinBuff.RelapsePrice => $"relapsing in rehab costs {pcnt} less",
            _ => ""
        };
    }

    public async Task PrintAssetsAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var houseTaxWarnRatio = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopHouseTaxWarnRatio)).ToType<decimal>();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        foreach (var asset in profile.Assets)
        {
            await ApplyPendingInterestAndTaxesAsync(db, asset, now, ct);
        }
        await db.SaveChangesAsync(ct);

        var soberChip = "";
        if (HasSoberChip(profile.StateData, now))
        {
            soberChip = $"[br]Sober chip: {DaysSober(profile.StateData, now)} days clean";
            if (CaliforniaSober(profile.StateData, now))
                soberChip += " (California sober)";
        }

        var ordered = profile.Assets.OrderByDescending(a => a.CurrentValue).ToList();
        if (ordered.Count == 0)
        {
            var emptyMessage = $"{gambler.User.FormatUsername()}, you don't have any assets.";
            if (!string.IsNullOrEmpty(soberChip))
                emptyMessage += $"{soberChip}.";
            await SendChatAsync(emptyMessage, autoDeleteAfter: TimeSpan.FromSeconds(60));
            return;
        }

        var lines = new List<string> { $"{gambler.User.FormatUsername()}'s assets:{soberChip}" };
        for (var i = 0; i < ordered.Count; i++)
        {
            lines.Add($"{i + 1}: {FormatAsset(ordered[i], houseTaxWarnRatio, now)}");
        }
        await SendChatAsync(string.Join("[br]", lines), autoDeleteAfter: TimeSpan.FromSeconds(60));
    }

    public async Task PrintSmashableShopAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var smashablePrice = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopSmashablePrice)).ToType<decimal>();
        var types = Enum.GetValues<SmashableType>();
        var lines = types.Select((t, idx) => $"{idx + 1}: {t} - ${smashablePrice:N0} KKK");
        await SendChatAsync($"{gambler.User.FormatUsername()}:[br]{string.Join("[br]", lines)}", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessSmashablePurchaseAsync(GamblerDbModel gambler, int slot, CancellationToken ct = default)
    {
        var smashTypes = Enum.GetValues<SmashableType>();
        var index = slot - 1;
        if (index < 0 || index >= smashTypes.Length)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, invalid smashable type. 1 - {smashTypes.Length}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopSmashablePrice,
            BuiltIn.Keys.KasinoShopMaxValueChangeReports
        ]);
        var smashablePrice = settings[BuiltIn.Keys.KasinoShopSmashablePrice].ToType<decimal>();
        var maxValueChangeReports = settings[BuiltIn.Keys.KasinoShopMaxValueChangeReports].ToType<int>();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
        var chosenType = smashTypes[index];

        if (profile.Assets.Any(a => a.AssetType == AssetType.Smashable && a.Name.EndsWith(chosenType.ToString(), StringComparison.Ordinal)))
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you can only have one of each. Finish smashing your {chosenType} first.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
        var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);
        if (net < smashablePrice)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you don't have enough krypto to buy smashables. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var asset = new KasinoShopProfileAssetDbModel
        {
            ProfileId = profile.Id,
            OriginalValue = smashablePrice,
            CurrentValue = smashablePrice,
            Name = chosenType.ToString(),
            AssetType = AssetType.Smashable,
            State = KasinoShopProfileAssetState.None,
            Acquired = now,
            AcquiredUnixEpochSeconds = now.ToUnixTimeSeconds()
        };
        SetSmashableExtra(asset, new SmashableExtraData { SmashableType = chosenType });
        db.KasinoShopAssets.Add(asset);
        AddValueChangeReport(db, asset, 0m, 0m, now, maxValueChangeReports, "Purchased");
        profile.KryptoBalance -= smashablePrice;

        await db.SaveChangesAsync(ct);
        await SendChatAsync($"Check out {gambler.User.FormatUsername()}'s new {asset.Name}", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessAssetSaleAsync(GamblerDbModel gambler, int assetId, CancellationToken ct = default)
    {
        var saleSettings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopMetalSellCooldownDays,
            BuiltIn.Keys.KasinoShopStakeLockDays,
            BuiltIn.Keys.KasinoShopAssetSaleFee,
            BuiltIn.Keys.KasinoShopSkinBuffs,
            BuiltIn.Keys.KasinoShopHouseTaxWarnRatio
        ]);
        var metalSellCooldownDays = saleSettings[BuiltIn.Keys.KasinoShopMetalSellCooldownDays].ToType<int>();
        var stakeLockDays = saleSettings[BuiltIn.Keys.KasinoShopStakeLockDays].ToType<int>();
        var assetSaleFee = saleSettings[BuiltIn.Keys.KasinoShopAssetSaleFee].ToType<decimal>();
        var skinBuffs = saleSettings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();
        var warnRatio = saleSettings[BuiltIn.Keys.KasinoShopHouseTaxWarnRatio].ToType<decimal>();

        await using var db = new ApplicationDbContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        var asset = profile.Assets.FirstOrDefault(a => a.Id == assetId);
        if (asset == null)
        {
            await tx.RollbackAsync(ct);
            await SendChatAsync($"{gambler.User.FormatUsername()}, you don't have any assets with id {assetId}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await ApplyPendingInterestAndTaxesAsync(db, asset, now, ct);

        if (asset.AssetType == AssetType.Investment && asset.Investment is { InvestmentType: InvestmentType.Gold or InvestmentType.Silver } metalInv)
        {
            var daysHeld = (now - asset.Acquired).Days;
            if (daysHeld < metalSellCooldownDays)
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                await SendChatAsync(
                    $"{gambler.User.FormatUsername()}, you can't sell your {metalInv.InvestmentType} investment yet, It's been less than {metalSellCooldownDays} days since you bought it. {metalSellCooldownDays - daysHeld} days until it arrives.",
                    autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }
        }

        if (asset.AssetType == AssetType.Investment && asset.Investment is { InvestmentType: InvestmentType.Stake })
        {
            var daysHeld = (now - asset.Acquired).Days;
            if (daysHeld < stakeLockDays)
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                await SendChatAsync(
                    $"{gambler.User.FormatUsername()}, you can't sell your Stake yet, {stakeLockDays - daysHeld} days until it unlocks.",
                    autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            var stakeValue = asset.CurrentValue;
            db.KasinoShopAssets.Remove(asset);
            profile.KryptoBalance += stakeValue;
            var stakeOutstanding = GetOutstandingLoanBalanceFromLoaded(profile);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you unstaked {await stakeValue.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, stakeOutstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (asset.AssetType == AssetType.Smashable)
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, nobody wants to buy your crack finger stained {FormatAsset(asset, warnRatio, now)}.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (asset.AssetType == AssetType.Car && (GetCarExtra(asset)?.IsAtWork == true || asset.State.HasFlag(KasinoShopProfileAssetState.IsAtWork)))
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you can't sell your car right now because you need it to get home from work.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var saleFeeRate = assetSaleFee * Math.Max(0m, 1m - GetSkinBonus(profile, profile.Assets, SkinBuff.SaleFee, skinBuffs));
        var value = asset.CurrentValue;
        var rawSaleFee = value * saleFeeRate;
        var tax = Math.Max(0m, asset.Investment?.TaxesOwed ?? 0m);
        var netProceeds = Math.Max(0m, value - rawSaleFee);
        var deductedTax = Math.Min(tax, netProceeds);
        var forgivenTax = tax - deductedTax;
        var payout = Math.Max(0m, value - rawSaleFee - tax);
        var display = FormatAsset(asset, warnRatio, now);

        profile.KryptoBalance += payout;
        if (profile.StateData.EquippedSkinAssetId == asset.Id)
        {
            profile.StateData.EquippedSkinAssetId = null;
        }

        db.KasinoShopAssets.Remove(asset);
        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var taxNote = "";
        if (deductedTax > 0)
        {
            taxNote = $" Unpaid taxes of {await deductedTax.FormatKasinoCurrencyAsync()} were also deducted.";
        }
        if (forgivenTax > 0)
        {
            taxNote += $" Remaining {await forgivenTax.FormatKasinoCurrencyAsync()} tax shortfall was forgiven.";
        }

        await SendChatAsync(
            $"{gambler.User.FormatUsername()} sold {display} worth {await value.FormatKasinoCurrencyAsync()}. The kasino's {saleFeeRate * 100:0.#}% cut of {await rawSaleFee.FormatKasinoCurrencyAsync()} was deducted.{taxNote} {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
            autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessSmashAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopMaxValueChangeReports,
            BuiltIn.Keys.KasinoShopHouseTaxWarnRatio,
            BuiltIn.Keys.KasinoShopSmashCarousel
        ]);
        var maxValueChangeReports = settings[BuiltIn.Keys.KasinoShopMaxValueChangeReports].ToType<int>();
        var houseTaxWarnRatio = settings[BuiltIn.Keys.KasinoShopHouseTaxWarnRatio].ToType<decimal>();
        var smashCarousel = settings[BuiltIn.Keys.KasinoShopSmashCarousel].JsonDeserialize<List<string>>() ?? [];

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        var smashables = profile.Assets.Where(a => a.AssetType == AssetType.Smashable).ToList();
        var messages = new List<string>();

        if (smashables.Count > 0)
        {
            foreach (var item in smashables)
            {
                ApplySmashableHit(db, item, maxValueChangeReports, now);
                var display = FormatAsset(item, houseTaxWarnRatio, now);
                messages.Add($"{gambler.User.FormatUsername()}, you smashed {display}.");
                if (item.CurrentValue <= 0)
                {
                    messages.Add($"{gambler.User.FormatUsername()}, {display} is worthless now so you throw it away.");
                    db.KasinoShopAssets.Remove(item);
                }

                if (Money.GetRandomNumber(gambler, 0, 100) < 50) break;
            }
        }
        else
        {
            var physicals = profile.Assets.Where(a =>
                (a.AssetType == AssetType.Investment && a.Investment != null &&
                 a.Investment.InvestmentType != InvestmentType.Stake &&
                 a.Investment.InvestmentType != InvestmentType.Skin) ||
                a.AssetType == AssetType.Car).ToList();

            if (physicals.Count == 0)
            {
                await SendChatAsync($"{gambler.User.FormatUsername()}, you don't have anything to smash.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }

            var target = physicals[Money.GetRandomNumber(gambler, 0, physicals.Count - 1)];
            await ApplyPendingInterestAndTaxesAsync(db, target, now, ct);
            ApplyPhysicalSmash(db, target, maxValueChangeReports, now);

            var targetDisplay = FormatAsset(target, houseTaxWarnRatio, now);
            messages.Add($"{gambler.User.FormatUsername()}, you smashed {targetDisplay}.");
            if (target.CurrentValue <= 0)
            {
                messages.Add($"{gambler.User.FormatUsername()}, {targetDisplay} is worthless now so you throw it away.");
                db.KasinoShopAssets.Remove(target);
            }
        }

        await ApplySmashLoanDiscountAsync(db, profile.Id, ct);
        await db.SaveChangesAsync(ct);

        foreach (var msg in messages)
        {
            await SendChatAsync(msg, autoDeleteAfter: TimeSpan.FromSeconds(10));
        }

        if (smashCarousel.Count > 0)
        {
            var idx = Money.GetRandomNumber(gambler, 0, smashCarousel.Count - 1);
            await SendChatAsync($"[img]{smashCarousel[idx]}[/img]", autoDeleteAfter: TimeSpan.FromSeconds(10));
        }
    }

    private static void ApplySmashableHit(
        ApplicationDbContext db,
        KasinoShopProfileAssetDbModel asset,
        int maxValueChangeReports,
        DateTimeOffset now)
    {
        if (!asset.State.HasFlag(KasinoShopProfileAssetState.IsSmashed))
        {
            asset.Name = $"Smashed {asset.Name}";
            asset.State |= KasinoShopProfileAssetState.IsSmashed;
        }

        var oldVal = asset.CurrentValue;
        var drop = asset.OriginalValue / 2m;
        asset.CurrentValue = Math.Max(0m, asset.CurrentValue - drop);
        var pct = -100m;
        if (oldVal > 0)
        {
            pct = (asset.CurrentValue - oldVal) / oldVal * 100m;
        }
        AddValueChangeReport(db, asset, asset.CurrentValue - oldVal, pct, now, maxValueChangeReports, "Smashed");
    }

    private static void ApplyPhysicalSmash(
        ApplicationDbContext db,
        KasinoShopProfileAssetDbModel asset,
        int maxValueChangeReports,
        DateTimeOffset now)
    {
        var oldVal = asset.CurrentValue;
        if (asset.AssetType == AssetType.Car)
        {
            asset.CurrentValue = Math.Max(0m, asset.CurrentValue - asset.CurrentValue / 4m);
        }
        else if (asset.AssetType == AssetType.Investment && asset.Investment != null)
        {
            var divisor = asset.Investment.InvestmentType switch
            {
                InvestmentType.House => 25.0m,
                InvestmentType.Gold or InvestmentType.Silver => 20.0m,
                InvestmentType.Shoes => 4.0m,
                _ => 1.0m
            };

            var basis = Math.Min(asset.OriginalValue, asset.CurrentValue);
            asset.CurrentValue = Math.Max(0m, asset.CurrentValue - basis / divisor);
        }

        var pct = 0m;
        if (oldVal > 0)
        {
            pct = (asset.CurrentValue - oldVal) / oldVal * 100m;
        }
        AddValueChangeReport(db, asset, asset.CurrentValue - oldVal, pct, now, maxValueChangeReports, "Smashed");
    }

    public async Task<string> GetTaxedAssetsAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var houseTaxWarnRatio = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopHouseTaxWarnRatio)).ToType<decimal>();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        var houses = profile.Assets.Where(a => a.Investment?.InvestmentType == InvestmentType.House).ToList();
        foreach (var asset in houses)
        {
            await ApplyPendingInterestAndTaxesAsync(db, asset, now, ct);
        }
        await db.SaveChangesAsync(ct);

        var parts = new List<string>();
        foreach (var asset in houses.Where(a => a.Investment!.TaxesOwed > 0))
        {
            parts.Add($"(ID: {asset.Id}) {FormatAsset(asset, houseTaxWarnRatio, now)} - you owe {await asset.Investment!.TaxesOwed.FormatKasinoCurrencyAsync()}.");
        }
        return string.Join("[br]", parts);
    }

    public async Task ProcessTaxPaymentAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        if (amount <= 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, tax payment must be positive.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var taxSettings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopHouseForeclosureRatio,
            BuiltIn.Keys.KasinoShopHouseTaxWarnRatio
        ]);
        var houseForeclosureRatio = taxSettings[BuiltIn.Keys.KasinoShopHouseForeclosureRatio].ToType<decimal>();
        var houseTaxWarnRatio = taxSettings[BuiltIn.Keys.KasinoShopHouseTaxWarnRatio].ToType<decimal>();

        await using var db = new ApplicationDbContext();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        KasinoShopProfileAssetDbModel? house = null;
        foreach (var asset in profile.Assets.Where(a => a.Investment?.InvestmentType == InvestmentType.House))
        {
            await ApplyPendingInterestAndTaxesAsync(db, asset, now, ct);
            if (asset.Investment!.TaxesOwed > 0)
            {
                house = asset;
            }
        }

        if (house == null || house.Investment == null)
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await SendChatAsync($"{gambler.User.FormatUsername()}, no taxable assets found to pay taxes on.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var owed = house.Investment.TaxesOwed;
        if (amount > owed) amount = owed;

        if (amount > profile.KryptoBalance)
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
            await SendChatAsync($"{gambler.User.FormatUsername()}, you can't afford to pay {await amount.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            await SendChatAsync(await FormatBalanceTextAsync(profile.KryptoBalance, outstanding), autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        profile.KryptoBalance -= amount;
        house.Investment.TaxesOwed = Math.Max(0m, house.Investment.TaxesOwed - amount);
        house.Investment.InForeclosure = house.Investment.TaxesOwed > house.CurrentValue * houseForeclosureRatio;
        if (house.Investment.InForeclosure) house.State |= KasinoShopProfileAssetState.IsInForeclosure;
        else house.State &= ~KasinoShopProfileAssetState.IsInForeclosure;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var remainingParts = new List<string>();
        foreach (var asset in profile.Assets.Where(a => a.Investment?.InvestmentType == InvestmentType.House && a.Investment.TaxesOwed > 0))
        {
            remainingParts.Add($"(ID: {asset.Id}) {FormatAsset(asset, houseTaxWarnRatio, now)} - you owe {await asset.Investment!.TaxesOwed.FormatKasinoCurrencyAsync()}.");
        }
        var remainingText = string.Join("[br]", remainingParts);
        await SendChatAsync($"{gambler.User.FormatUsername()}, you paid {await amount.FormatKasinoCurrencyAsync()} in taxes.[br]{remainingText}", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task PrintCarListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var carPrices = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopCarPrices)).JsonDeserialize<Dictionary<Cars, decimal>>() ?? new();
        var lines = new List<string>();
        for (var i = 0; i < CarMenuOrder.Length; i++)
        {
            var carType = CarMenuOrder[i];
            if (carPrices.TryGetValue(carType, out var price))
            {
                lines.Add($"{i + 1}: {carType} worth ${price:N2} KKK");
            }
        }
        await SendChatAsync($"Cars for sale:[br]{string.Join("[br]", lines)}", autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessCarPurchaseAsync(GamblerDbModel gambler, Cars carType, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopCarPrices,
            BuiltIn.Keys.KasinoShopMaxCarsWithHouse,
            BuiltIn.Keys.KasinoShopHouseTaxWarnRatio
        ]);
        var carPrices = settings[BuiltIn.Keys.KasinoShopCarPrices].JsonDeserialize<Dictionary<Cars, decimal>>() ?? new();
        var maxCarsWithHouse = settings[BuiltIn.Keys.KasinoShopMaxCarsWithHouse].ToType<int>();
        var houseTaxWarnRatio = settings[BuiltIn.Keys.KasinoShopHouseTaxWarnRatio].ToType<decimal>();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true);

        if (!carPrices.TryGetValue(carType, out var price))
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, invalid car choice.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var hasHouse = profile.Assets.Any(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.House);
        var cars = profile.Assets.Where(a => a.AssetType == AssetType.Car).ToList();

        if (cars.Any(c => GetCarExtra(c)?.CarType == carType))
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you already have a {carType}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (!hasHouse && cars.Count > 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you have nowhere to put another car until you get a house!", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (hasHouse && cars.Count >= maxCarsWithHouse)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, your garage is already full of cars, you can't fit any more.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
        var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);
        if (price > net)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you can't afford this car.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var car = new KasinoShopProfileAssetDbModel
        {
            ProfileId = profile.Id,
            OriginalValue = price,
            CurrentValue = price,
            Name = carType.ToString(),
            AssetType = AssetType.Car,
            State = KasinoShopProfileAssetState.None,
            Acquired = now,
            AcquiredUnixEpochSeconds = now.ToUnixTimeSeconds()
        };
        SetCarExtra(car, new CarExtraData
        {
            CarType = carType,
            JobValue = price / 10m,
            LastWorked = null,
            ShiftEndsAt = null,
            IsAtWork = false
        });

        db.KasinoShopAssets.Add(car);
        profile.KryptoBalance -= price;
        await db.SaveChangesAsync(ct);

        await SendChatAsync($"{gambler.User.FormatUsername()}, you bought {FormatAsset(car, houseTaxWarnRatio, now)}", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessWorkJobAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopPsychosisClearDays,
            BuiltIn.Keys.KasinoShopWorkShiftHours
        ]);
        var psychosisClearDays = settings[BuiltIn.Keys.KasinoShopPsychosisClearDays].ToType<double>();
        var workShiftHours = settings[BuiltIn.Keys.KasinoShopWorkShiftHours].ToType<double>();

        await using var db = new ApplicationDbContext();
        var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true);
        var now = DateTimeOffset.UtcNow;

        if (IsPsychotic(profile.StateData, psychosisClearDays, now))
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, go to work? This is work. You're the best gambler in the world and you're going to show these damn riggers what for. Get back to it.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var cars = profile.Assets.Where(a => a.AssetType == AssetType.Car).ToList();
        if (cars.Count == 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you don't have a car to get a job with.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var availableCar = cars.FirstOrDefault(c => !(GetCarExtra(c)?.IsAtWork ?? false) && !c.State.HasFlag(KasinoShopProfileAssetState.IsAtWork));
        if (availableCar == null)
        {
            var soonest = cars
                .Select(c => GetCarExtra(c)?.ShiftEndsAt ?? (GetCarExtra(c)?.LastWorked + TimeSpan.FromHours(workShiftHours)))
                .Where(d => d.HasValue)
                .Min();
            var left = TimeSpan.Zero;
            if (soonest.HasValue) left = soonest.Value - now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            await SendChatAsync($"{gambler.User.FormatUsername()}, you are already at work. You have {left.TotalHours:N2} hours left at work.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var extra = GetCarExtra(availableCar) ?? new CarExtraData { CarType = (Cars)(availableCar.AssetSubType ?? 0), JobValue = availableCar.OriginalValue / 10m };
        extra.IsAtWork = true;
        extra.LastWorked = now;
        extra.ShiftEndsAt = now + TimeSpan.FromHours(workShiftHours);
        SetCarExtra(availableCar, extra);

        await db.SaveChangesAsync(ct);
        SignalScheduler();
        await SendChatAsync($"{gambler.User.FormatUsername()} is going to work.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    private async Task CompleteCarShiftAsync(int assetId, CancellationToken ct)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopSkinBuffs,
            BuiltIn.Keys.KasinoShopMaxValueChangeReports,
            BuiltIn.Keys.KasinoShopCarWreckChance,
            BuiltIn.Keys.KasinoShopCarWreckChanceFromWear,
            BuiltIn.Keys.KasinoShopCarWreckChanceOnCrack
        ]);
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();
        var maxValueChangeReports = settings[BuiltIn.Keys.KasinoShopMaxValueChangeReports].ToType<int>();
        var carWreckChance = settings[BuiltIn.Keys.KasinoShopCarWreckChance].ToType<double>();
        var carWreckChanceFromWear = settings[BuiltIn.Keys.KasinoShopCarWreckChanceFromWear].ToType<double>();
        var carWreckChanceOnCrack = settings[BuiltIn.Keys.KasinoShopCarWreckChanceOnCrack].ToType<double>();

        await using var db = new ApplicationDbContext();
        var asset = await db.KasinoShopAssets
            .Include(a => a.Profile).ThenInclude(p => p.User)
            .Include(a => a.Profile).ThenInclude(p => p.Assets).ThenInclude(pa => pa.Investment)
            .Include(a => a.ValueChangeReports)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.Id == assetId, ct);

        if (asset == null || asset.AssetType != AssetType.Car) return;

        var extra = GetCarExtra(asset);
        if (extra == null || !extra.IsAtWork)
        {
            asset.State &= ~KasinoShopProfileAssetState.IsAtWork;
            await db.SaveChangesAsync(ct);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var profile = asset.Profile;
        var name = profile.User.FormatUsername();

        var workPayBonus = GetSkinBonus(profile, profile.Assets, SkinBuff.WorkPay, skinBuffs);
        var jobValue = extra.JobValue * (1m + workPayBonus);

        var oldVal = asset.CurrentValue;
        var wearDrop = extra.JobValue / 5m;
        asset.CurrentValue = Math.Max(0m, asset.CurrentValue - wearDrop);
        var wearPct = 0m;
        if (oldVal > 0)
        {
            wearPct = (asset.CurrentValue - oldVal) / oldVal * 100m;
        }
        AddValueChangeReport(db, asset, asset.CurrentValue - oldVal, wearPct, now, maxValueChangeReports, "Work shift wear");

        var originalRatio = 0m;
        if (asset.OriginalValue > 0)
        {
            originalRatio = Math.Clamp(asset.CurrentValue / asset.OriginalValue, 0m, 1m);
        }
        var wreckChance = carWreckChance + carWreckChanceFromWear * (double)(1m - originalRatio);
        if (profile.StateData.LastSmokedCrack.HasValue && extra.LastWorked.HasValue && profile.StateData.LastSmokedCrack.Value > extra.LastWorked.Value)
        {
            wreckChance += carWreckChanceOnCrack;
        }

        extra.IsAtWork = false;
        extra.ShiftEndsAt = null;
        SetCarExtra(asset, extra);
        profile.KryptoBalance += jobValue;

        var totalled = asset.CurrentValue <= 0 || Random.Shared.NextDouble() < wreckChance;
        if (totalled)
        {
            db.KasinoShopAssets.Remove(asset);
        }

        await db.SaveChangesAsync(ct);

        await SendRoomAsync($"{name} finished their shift and earned {await jobValue.FormatKasinoCurrencyAsync()}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        if (totalled)
        {
            await SendRoomAsync($"{name} totalled their car on their way home from work.", autoDeleteAfter: TimeSpan.FromSeconds(10));
        }
    }
}
