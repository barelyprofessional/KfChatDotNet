using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using KfChatDotNetBot.Settings;

namespace KfChatDotNetBot.Services.KasinoShop;

public partial class KasinoShopService
{
    private static int SafeRoundToInt(decimal value)
        => (int)Math.Clamp(Math.Round(value), int.MinValue, int.MaxValue);

    private static List<ShoeOfferModel> RollShoeOffers(
        GamblerDbModel gambler,
        Dictionary<ShoeBrand, ShoePriceRangeSetting> shoePriceRanges)
    {
        var offers = new List<ShoeOfferModel>();
        foreach (var brand in Enum.GetValues<ShoeBrand>())
        {
            if (shoePriceRanges.TryGetValue(brand, out var range))
            {
                var min = SafeRoundToInt(range.Min);
                var max = SafeRoundToInt(range.Max);
                var price = max >= min ? Money.GetRandomNumber(gambler, min, max) : min;
                offers.Add(new ShoeOfferModel { Brand = brand, Price = price });
            }
        }
        return offers;
    }

    private static bool EnsureShoeMarketFresh(
        KasinoShopProfileDbModel profile,
        GamblerDbModel gambler,
        double shoeMarketRefreshHours,
        Dictionary<ShoeBrand, ShoePriceRangeSetting> shoePriceRanges,
        DateTimeOffset now)
    {
        var sd = profile.StateData;
        var refresh = TimeSpan.FromHours(shoeMarketRefreshHours);
        if (sd.ShoeMarketOffers.Count == 0 || !sd.ShoeMarketOpened.HasValue || now - sd.ShoeMarketOpened.Value > refresh)
        {
            sd.ShoeMarketOpened = now;
            sd.ShoeMarketOffers = RollShoeOffers(gambler, shoePriceRanges);
            return true;
        }
        return false;
    }

    public async Task PrintInvestmentsAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var houseTaxWarnRatio = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopHouseTaxWarnRatio)).ToType<decimal>();

        string message;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeValueChanges: true);
            var now = DateTimeOffset.UtcNow;

            foreach (var asset in profile.Assets.Where(a => a.AssetType == AssetType.Investment))
            {
                await ApplyPendingInterestAndTaxesAsync(db, asset, now, ct);
            }
            await db.SaveChangesAsync(ct);

            var investments = profile.Assets
                .Where(a => a.AssetType == AssetType.Investment && a.Investment != null)
                .OrderByDescending(a => a.CurrentValue)
                .ToList();

            if (investments.Count == 0)
            {
                message = $"{gambler.User.FormatUsername()}, you don't have any investments.";
            }
            else
            {
                var lines = new List<string> { $"{gambler.User.FormatUsername()}'s investments:" };
                for (var i = 0; i < investments.Count; i++)
                {
                    lines.Add($"{i + 1}: {FormatAsset(investments[i], houseTaxWarnRatio, now)}");
                }
                message = string.Join("[br]", lines);
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(message, autoDeleteAfter: TimeSpan.FromSeconds(60));
    }

    public async Task PrintInvestmentPricesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopGoldBasePriceOz,
            BuiltIn.Keys.KasinoShopSilverBasePriceOz,
            BuiltIn.Keys.KasinoShopBaseHousePrice
        ]);
        var goldBasePriceOz = settings[BuiltIn.Keys.KasinoShopGoldBasePriceOz].ToType<decimal>();
        var silverBasePriceOz = settings[BuiltIn.Keys.KasinoShopSilverBasePriceOz].ToType<decimal>();
        var baseHousePrice = settings[BuiltIn.Keys.KasinoShopBaseHousePrice].ToType<decimal>();

        var msg = $"Investments for sale:[br]" +
                  $"1: Gold - {await (goldBasePriceOz / 10m).FormatKasinoCurrencyAsync()} per 1/10 oz ({await goldBasePriceOz.FormatKasinoCurrencyAsync()}/oz)[br]" +
                  $"2: Silver - {await silverBasePriceOz.FormatKasinoCurrencyAsync()} per oz[br]" +
                  $"3: House - starting at {await baseHousePrice.FormatKasinoCurrencyAsync()}";
        await SendChatAsync(msg, autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessInvestmentAsync(GamblerDbModel gambler, int itemIndex, decimal? amount, CancellationToken ct = default)
    {
        if (itemIndex < 1 || itemIndex > 3)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, invalid investment choice. 1 - gold, 2 - silver, 3 - house.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopGoldBasePriceOz,
            BuiltIn.Keys.KasinoShopSilverBasePriceOz,
            BuiltIn.Keys.KasinoShopBaseHousePrice,
            BuiltIn.Keys.KasinoShopMaxInvestments,
            BuiltIn.Keys.KasinoShopMaxValueChangeReports,
            BuiltIn.Keys.KasinoShopGoldInterestRange,
            BuiltIn.Keys.KasinoShopSilverInterestRange,
            BuiltIn.Keys.KasinoShopHouseInterestRange
        ]);
        var goldBasePriceOz = settings[BuiltIn.Keys.KasinoShopGoldBasePriceOz].ToType<decimal>();
        var silverBasePriceOz = settings[BuiltIn.Keys.KasinoShopSilverBasePriceOz].ToType<decimal>();
        var baseHousePrice = settings[BuiltIn.Keys.KasinoShopBaseHousePrice].ToType<decimal>();
        var maxInvestments = settings[BuiltIn.Keys.KasinoShopMaxInvestments].ToType<int>();
        var maxValueChangeReports = settings[BuiltIn.Keys.KasinoShopMaxValueChangeReports].ToType<int>();

        string reply;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);

            var purchaseAmount = amount ?? itemIndex switch
            {
                1 => goldBasePriceOz / 10m,
                2 => silverBasePriceOz,
                3 => baseHousePrice,
                _ => 0m
            };

            var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
            var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);
            if (purchaseAmount > net)
            {
                reply = $"{gambler.User.FormatUsername()}, you can't afford this investment. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
            }
            else
            {
                var investmentCount = profile.Assets.Count(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType != InvestmentType.House);
                if (investmentCount >= maxInvestments && itemIndex != 3)
                {
                    reply = $"{gambler.User.FormatUsername()}, you already have {maxInvestments} investments, you couldn't keep track of any more even if you tried.";
                }
                else if (itemIndex == 3 && profile.Assets.Any(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.House))
                {
                    reply = $"{gambler.User.FormatUsername()}, you already have a house, sell it first if you want a different one.";
                }
                else
                {
                    InvestmentType invType = default;
                    string name = "";
                    DecimalRangeSetting range = new();
                    string? error = null;

                    switch (itemIndex)
                    {
                        case 1:
                            var tenthGold = goldBasePriceOz / 10m;
                            if (purchaseAmount < tenthGold)
                            {
                                error = $"{gambler.User.FormatUsername()}, you have to buy at least 1/10 oz of gold, currently worth {await goldBasePriceOz.FormatKasinoCurrencyAsync()} per oz.";
                            }
                            else if (tenthGold > 0 && purchaseAmount % tenthGold != 0)
                            {
                                error = $"{gambler.User.FormatUsername()}, you can only buy gold in 1/10oz increments.";
                            }
                            else
                            {
                                var goldForm = Money.GetRandomDouble(gambler) < 0.5 ? "chain" : "coin";
                                if (purchaseAmount > goldBasePriceOz * 10m) goldForm = "bar";
                                invType = InvestmentType.Gold;
                                name = $"Gold {goldForm}";
                                range = settings[BuiltIn.Keys.KasinoShopGoldInterestRange].JsonDeserialize<DecimalRangeSetting>() ?? new();
                            }
                            break;

                        case 2:
                            if (purchaseAmount < silverBasePriceOz || (silverBasePriceOz > 0 && purchaseAmount % silverBasePriceOz != 0))
                            {
                                error = $"{gambler.User.FormatUsername()}, you can only buy silver in 1oz increments, currently worth {await silverBasePriceOz.FormatKasinoCurrencyAsync()} per oz.";
                            }
                            else
                            {
                                var silverForm = Money.GetRandomDouble(gambler) < 0.5 ? "chain" : "coin";
                                if (purchaseAmount > silverBasePriceOz * 10m) silverForm = "bar";
                                invType = InvestmentType.Silver;
                                name = $"Silver {silverForm}";
                                range = settings[BuiltIn.Keys.KasinoShopSilverInterestRange].JsonDeserialize<DecimalRangeSetting>() ?? new();
                            }
                            break;

                        case 3:
                            if (purchaseAmount < baseHousePrice)
                            {
                                error = $"{gambler.User.FormatUsername()}, the cheapest available house is currently worth {await baseHousePrice.FormatKasinoCurrencyAsync()}.";
                            }
                            else
                            {
                                invType = InvestmentType.House;
                                name = purchaseAmount switch
                                {
                                    var a when a > baseHousePrice * 10000m => "Private Island",
                                    var a when a > baseHousePrice * 1000m => "Compound",
                                    var a when a > baseHousePrice * 100m => "McMansion",
                                    var a when a > baseHousePrice * 10m => "House",
                                    _ => "Crack Shack"
                                };
                                range = settings[BuiltIn.Keys.KasinoShopHouseInterestRange].JsonDeserialize<DecimalRangeSetting>() ?? new();
                            }
                            break;

                        default:
                            throw new InvalidOperationException("Unexpected investment choice.");
                    }

                    if (error != null)
                    {
                        reply = error;
                    }
                    else
                    {
                        var now = DateTimeOffset.UtcNow;
                        var asset = CreateInvestmentAsset(db, profile.Id, invType, name, purchaseAmount, range, maxValueChangeReports, now);
                        profile.KryptoBalance -= purchaseAmount;
                        await db.SaveChangesAsync(ct);

                        reply = $"{gambler.User.FormatUsername()} is the proud new owner of a {asset.Name} worth {await asset.OriginalValue.FormatKasinoCurrencyAsync()}.";
                    }
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessStakeAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        if (amount <= 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, stake amount must be positive.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopMaxInvestments,
            BuiltIn.Keys.KasinoShopMinStakeAmount,
            BuiltIn.Keys.KasinoShopStakeInterestRange,
            BuiltIn.Keys.KasinoShopMaxValueChangeReports,
            BuiltIn.Keys.KasinoShopHouseTaxWarnRatio
        ]);
        var maxInvestments = settings[BuiltIn.Keys.KasinoShopMaxInvestments].ToType<int>();
        var minStakeAmount = settings[BuiltIn.Keys.KasinoShopMinStakeAmount].ToType<decimal>();
        var stakeInterestRange = settings[BuiltIn.Keys.KasinoShopStakeInterestRange].JsonDeserialize<DecimalRangeSetting>() ?? new();
        var maxValueChangeReports = settings[BuiltIn.Keys.KasinoShopMaxValueChangeReports].ToType<int>();
        var houseTaxWarnRatio = settings[BuiltIn.Keys.KasinoShopHouseTaxWarnRatio].ToType<decimal>();

        string reply;
        var autoDelete = TimeSpan.FromSeconds(10);
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
            var now = DateTimeOffset.UtcNow;

            var existingStake = profile.Assets.FirstOrDefault(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.Stake);
            if (existingStake != null)
            {
                await ApplyPendingInterestAndTaxesAsync(db, existingStake, now, ct);
                await db.SaveChangesAsync(ct);
                reply = $"{gambler.User.FormatUsername()}, you already have a stake, you can only have one:[br]{FormatAsset(existingStake, houseTaxWarnRatio, now)}";
            }
            else
            {
                var investmentCount = profile.Assets.Count(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType != InvestmentType.House);
                var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
                var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);

                if (investmentCount >= maxInvestments)
                {
                    reply = $"{gambler.User.FormatUsername()}, you already have {maxInvestments} investments, you couldn't keep track of any more even if you tried.";
                }
                else if (net < amount)
                {
                    reply = $"{gambler.User.FormatUsername()}, you don't have enough krypto to stake {await amount.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
                }
                else if (amount < minStakeAmount)
                {
                    reply = $"{gambler.User.FormatUsername()}, you have to stake a minimum of {await minStakeAmount.FormatKasinoCurrencyAsync()} krypto.";
                }
                else
                {
                    var stake = CreateInvestmentAsset(db, profile.Id, InvestmentType.Stake, "Stake", amount, stakeInterestRange, maxValueChangeReports, now);
                    profile.KryptoBalance -= amount;
                    await db.SaveChangesAsync(ct);

                    reply = $"{gambler.User.FormatUsername()}, you staked {await amount.FormatKasinoCurrencyAsync()} krypto.[br]{FormatAsset(stake, houseTaxWarnRatio, now)} {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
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

    public async Task ProcessUnstakeAsync(GamblerDbModel gambler, decimal? amount, int? stakeId, bool unstakeAll, CancellationToken ct = default)
    {
        var name = gambler.User.FormatUsername();
        if (!unstakeAll && amount is <= 0)
        {
            await SendChatAsync($"{name}, unstake amount must be greater than zero.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopStakeLockDays,
            BuiltIn.Keys.KasinoShopMaxValueChangeReports
        ]);
        var stakeLockDays = settings[BuiltIn.Keys.KasinoShopStakeLockDays].ToType<int>();
        var maxValueChangeReports = settings[BuiltIn.Keys.KasinoShopMaxValueChangeReports].ToType<int>();

        string reply;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
            var now = DateTimeOffset.UtcNow;

            var stakes = profile.Assets
                .Where(a => a.AssetType == AssetType.Investment &&
                            a.Investment?.InvestmentType == InvestmentType.Stake &&
                            (!stakeId.HasValue || a.Id == stakeId.Value))
                .ToList();

            if (stakes.Count == 0)
            {
                reply = $"{name}, you don't have a matching stake.";
            }
            else
            {
                var lockDuration = TimeSpan.FromDays(stakeLockDays);
                var unlocked = stakes.Where(s => now - s.Acquired >= lockDuration).ToList();
                if (unlocked.Count == 0)
                {
                    reply = $"{name}, your stake is still locked. Stakes unlock after {stakeLockDays} days.";
                }
                else
                {
                    var remaining = unstakeAll || !amount.HasValue ? decimal.MaxValue : amount.Value;
                    decimal paidOut = 0m;

                    foreach (var stake in unlocked)
                    {
                        if (remaining <= 0) break;
                        await ApplyPendingInterestAndTaxesAsync(db, stake, now, ct);

                        var value = stake.CurrentValue;
                        var take = Math.Min(value, remaining);
                        if (take <= 0) continue;

                        if (take >= value)
                        {
                            db.KasinoShopAssets.Remove(stake);
                        }
                        else
                        {
                            stake.CurrentValue -= take;
                            var pct = value > 0 ? -(take / value) * 100m : 0m;
                            AddValueChangeReport(db, stake, -take, pct, now, maxValueChangeReports, "Partial unstake");
                        }

                        remaining -= take;
                        paidOut += take;
                    }

                    profile.KryptoBalance += paidOut;
                    var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
                    await db.SaveChangesAsync(ct);

                    reply = $"{name}, you unstaked {await paidOut.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task PrintShoeMarketAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopShoeMarketRefreshHours,
            BuiltIn.Keys.KasinoShopShoePriceRanges
        ]);
        var shoeMarketRefreshHours = settings[BuiltIn.Keys.KasinoShopShoeMarketRefreshHours].ToType<double>();
        var shoePriceRanges = settings[BuiltIn.Keys.KasinoShopShoePriceRanges].JsonDeserialize<Dictionary<ShoeBrand, ShoePriceRangeSetting>>() ?? new();

        var lines = new List<string> { "Shoes for sale:" };
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct);
            var now = DateTimeOffset.UtcNow;

            if (EnsureShoeMarketFresh(profile, gambler, shoeMarketRefreshHours, shoePriceRanges, now))
            {
                await db.SaveChangesAsync(ct);
            }

            for (var i = 0; i < profile.StateData.ShoeMarketOffers.Count; i++)
            {
                var offer = profile.StateData.ShoeMarketOffers[i];
                lines.Add($"{i + 1}: Investment Shoes: {offer.Brand} shoes worth {offer.Price:N2}");
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(string.Join("[br]", lines), autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessShoePurchaseAsync(GamblerDbModel gambler, int slot, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopShoeMarketRefreshHours,
            BuiltIn.Keys.KasinoShopShoePriceRanges,
            BuiltIn.Keys.KasinoShopMaxInvestments,
            BuiltIn.Keys.KasinoShopShoeInterestRange,
            BuiltIn.Keys.KasinoShopMaxValueChangeReports
        ]);
        var shoeMarketRefreshHours = settings[BuiltIn.Keys.KasinoShopShoeMarketRefreshHours].ToType<double>();
        var shoePriceRanges = settings[BuiltIn.Keys.KasinoShopShoePriceRanges].JsonDeserialize<Dictionary<ShoeBrand, ShoePriceRangeSetting>>() ?? new();
        var maxInvestments = settings[BuiltIn.Keys.KasinoShopMaxInvestments].ToType<int>();
        var shoeInterestRange = settings[BuiltIn.Keys.KasinoShopShoeInterestRange].JsonDeserialize<DecimalRangeSetting>() ?? new();
        var maxValueChangeReports = settings[BuiltIn.Keys.KasinoShopMaxValueChangeReports].ToType<int>();

        string reply;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
            var now = DateTimeOffset.UtcNow;

            var marketRefreshed = EnsureShoeMarketFresh(profile, gambler, shoeMarketRefreshHours, shoePriceRanges, now);

            var investmentCount = profile.Assets.Count(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType != InvestmentType.House);
            var index = slot - 1;
            if (investmentCount >= maxInvestments)
            {
                if (marketRefreshed) await db.SaveChangesAsync(ct);
                reply = $"{gambler.User.FormatUsername()}, you already have {maxInvestments} investments, you couldn't keep track of any more even if you tried.";
            }
            else if (index < 0 || index >= profile.StateData.ShoeMarketOffers.Count)
            {
                if (marketRefreshed) await db.SaveChangesAsync(ct);
                reply = $"{gambler.User.FormatUsername()}, invalid shoe choice. 1 - {profile.StateData.ShoeMarketOffers.Count}";
            }
            else
            {
                var offer = profile.StateData.ShoeMarketOffers[index];
                var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
                var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);
                if (net < offer.Price)
                {
                    if (marketRefreshed) await db.SaveChangesAsync(ct);
                    reply = $"{gambler.User.FormatUsername()}, you don't have enough krypto to buy {offer.Brand} shoes worth {offer.Price:N2}.[br]{await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
                }
                else
                {
                    var boughtBrand = offer.Brand;
                    var boughtPrice = offer.Price;
                    var shoe = CreateInvestmentAsset(db, profile.Id, InvestmentType.Shoes, $"{boughtBrand} shoes", boughtPrice, shoeInterestRange, maxValueChangeReports, now);
                    SetShoeExtra(shoe, new ShoeExtraData { Brand = boughtBrand });
                    profile.KryptoBalance -= boughtPrice;

                    // Restock the bought brand in place with a newly rolled offer
                    if (shoePriceRanges.TryGetValue(boughtBrand, out var range))
                    {
                        var min = SafeRoundToInt(range.Min);
                        var max = SafeRoundToInt(range.Max);
                        offer.Price = max >= min ? Money.GetRandomNumber(gambler, min, max) : min;
                    }

                    await db.SaveChangesAsync(ct);
                    reply = $"{gambler.User.FormatUsername()} is now the proud owner of a pair of new {boughtBrand} shoes worth {await boughtPrice.FormatKasinoCurrencyAsync()}.";
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task PrintCaseAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var casePrice = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopCasePrice)).ToType<decimal>();
        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, a case costs {await casePrice.FormatKasinoCurrencyAsync()} and has a random skin in it. !open case to open one, !my skins to see the skins you have.",
            autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessCaseOpeningAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopMaxInvestments,
            BuiltIn.Keys.KasinoShopCasePrice,
            BuiltIn.Keys.KasinoShopCaseOdds,
            BuiltIn.Keys.KasinoShopCaseVariety,
            BuiltIn.Keys.KasinoShopCsSkinMinBaseValue,
            BuiltIn.Keys.KasinoShopCsSkinObjects,
            BuiltIn.Keys.KasinoShopCsSkinTags,
            BuiltIn.Keys.KasinoShopCsSkinEmotes,
            BuiltIn.Keys.KasinoShopSkinInterestRange,
            BuiltIn.Keys.KasinoShopSkinBuffs,
            BuiltIn.Keys.KasinoShopMaxValueChangeReports
        ]);
        var maxInvestments = settings[BuiltIn.Keys.KasinoShopMaxInvestments].ToType<int>();
        var casePrice = settings[BuiltIn.Keys.KasinoShopCasePrice].ToType<decimal>();
        var caseOdds = settings[BuiltIn.Keys.KasinoShopCaseOdds].JsonDeserialize<List<CaseOddSettingEntry>>() ?? [];
        var caseVariety = settings[BuiltIn.Keys.KasinoShopCaseVariety].ToType<int>();
        var minBaseValue = settings[BuiltIn.Keys.KasinoShopCsSkinMinBaseValue].ToType<decimal>();
        var skinObjects = settings[BuiltIn.Keys.KasinoShopCsSkinObjects].JsonDeserialize<List<string>>() ?? [];
        var skinTags = settings[BuiltIn.Keys.KasinoShopCsSkinTags].JsonDeserialize<Dictionary<string, decimal>>() ?? new();
        var skinEmotes = settings[BuiltIn.Keys.KasinoShopCsSkinEmotes].JsonDeserialize<Dictionary<string, decimal>>() ?? new();
        var skinInterestRange = settings[BuiltIn.Keys.KasinoShopSkinInterestRange].JsonDeserialize<DecimalRangeSetting>() ?? new();
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();
        var maxValueChangeReports = settings[BuiltIn.Keys.KasinoShopMaxValueChangeReports].ToType<int>();

        string reply;
        var autoDelete = TimeSpan.FromSeconds(10);
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
            var name = gambler.User.FormatUsername();

            var investmentCount = profile.Assets.Count(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType != InvestmentType.House);
            var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
            var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);

            if (investmentCount >= maxInvestments)
            {
                reply = $"{name}, you already have {maxInvestments} investments, you couldn't keep track of any more even if you tried.";
            }
            else if (net < casePrice)
            {
                reply = $"{name}, you don't have enough krypto to open a case, it costs {await casePrice.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}";
            }
            else
            {
                var now = DateTimeOffset.UtcNow;
                var generated = GenerateCaseSkin(
                    db,
                    profile.Id,
                    gambler,
                    casePrice,
                    caseOdds,
                    caseVariety,
                    minBaseValue,
                    skinObjects,
                    skinTags,
                    skinEmotes,
                    skinInterestRange,
                    maxValueChangeReports,
                    now);
                if (generated == null)
                {
                    reply = $"{name}, cases are currently unavailable (no skins configured).";
                }
                else
                {
                    var (skinAsset, tag) = generated.Value;
                    profile.KryptoBalance -= casePrice;
                    await db.SaveChangesAsync(ct);

                    var buff = GetSkinBuffText(tag, skinBuffs);
                    var mult = casePrice > 0 ? skinAsset.OriginalValue / casePrice : 0m;
                    reply = $"{name} opened a case and got {skinAsset.Name} (ID: {skinAsset.Id}) worth {await skinAsset.OriginalValue.FormatKasinoCurrencyAsync()}, {mult:0.##}x what they paid!{(buff == "" ? "" : $"[br]Equip it with !equip {skinAsset.Id}: {buff}.")}";
                    autoDelete = TimeSpan.FromSeconds(30);
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: autoDelete);
    }

    public async Task PrintSkinsAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var skinBuffs = (await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopSkinBuffs)).JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();

        var skinEntries = new List<(string Equipped, string Name, int Id, decimal CurrentValue, string Buff)>();
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true, includeValueChanges: true);
            var now = DateTimeOffset.UtcNow;

            var skins = profile.Assets
                .Where(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.Skin)
                .ToList();

            if (skins.Count > 0)
            {
                foreach (var s in skins)
                {
                    await ApplyPendingInterestAndTaxesAsync(db, s, now, ct);
                }
                await db.SaveChangesAsync(ct);

                foreach (var skin in skins.OrderByDescending(s => s.CurrentValue))
                {
                    var extra = GetSkinExtra(skin);
                    var buff = extra != null ? GetSkinBuffText(extra.Tag, skinBuffs) : "";
                    var equipped = profile.StateData.EquippedSkinAssetId == skin.Id ? "(equipped) " : "";
                    skinEntries.Add((equipped, skin.Name, skin.Id, skin.CurrentValue, buff));
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        if (skinEntries.Count == 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you don't have any skins. !open case to get one.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var lines = new List<string> { $"{gambler.User.FormatUsername()}'s skins:" };
        foreach (var skin in skinEntries)
        {
            lines.Add($"{skin.Equipped}{skin.Name} (ID: {skin.Id}) worth {await skin.CurrentValue.FormatKasinoCurrencyAsync()} - {(skin.Buff == "" ? "no buff" : skin.Buff)}");
        }
        lines.Add("!equip <id> to equip one.");
        await SendChatAsync(string.Join("[br]", lines), autoDeleteAfter: TimeSpan.FromSeconds(30));
    }

    public async Task ProcessEquipSkinAsync(GamblerDbModel gambler, int skinId, CancellationToken ct = default)
    {
        var settings = await SettingsProvider.GetMultipleValuesAsync([
            BuiltIn.Keys.KasinoShopSkinBuffs,
            BuiltIn.Keys.KasinoShopSkinSwapCooldownHours
        ]);
        var skinBuffs = settings[BuiltIn.Keys.KasinoShopSkinBuffs].JsonDeserialize<Dictionary<string, SkinBuffSettingEntry>>() ?? new();
        var skinSwapCooldownHours = settings[BuiltIn.Keys.KasinoShopSkinSwapCooldownHours].ToType<double>();

        string reply;
        await _dbWriteLock.WaitAsync(ct);
        try
        {
            await using var db = new ApplicationDbContext();
            var profile = await LoadOrCreateProfileAsync(db, gambler, ct, includeAssets: true);
            var name = gambler.User.FormatUsername();
            var now = DateTimeOffset.UtcNow;

            var skin = profile.Assets.FirstOrDefault(a =>
                a.Id == skinId && a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.Skin);

            if (skin == null)
            {
                reply = $"{name}, you don't have a skin with id {skinId}.";
            }
            else if (profile.StateData.EquippedSkinAssetId == skin.Id)
            {
                reply = $"{name}, that skin is already equipped.";
            }
            else
            {
                var extra = GetSkinExtra(skin);
                var buff = extra != null ? GetSkinBuffText(extra.Tag, skinBuffs) : "";
                if (buff == "")
                {
                    reply = $"{name}, {skin.Name} doesn't do anything, so there's no point in equipping it.";
                }
                else if (profile.StateData.LastSkinSwap.HasValue && now < profile.StateData.LastSkinSwap.Value + TimeSpan.FromHours(skinSwapCooldownHours))
                {
                    var canSwapAt = profile.StateData.LastSkinSwap.Value + TimeSpan.FromHours(skinSwapCooldownHours);
                    reply = $"{name}, you can't equip another skin for {FormatTimeLeft(canSwapAt)}.";
                }
                else
                {
                    foreach (var existing in profile.Assets.Where(a => a.State.HasFlag(KasinoShopProfileAssetState.IsEquipped)))
                    {
                        existing.State &= ~KasinoShopProfileAssetState.IsEquipped;
                    }

                    skin.State |= KasinoShopProfileAssetState.IsEquipped;
                    profile.StateData.EquippedSkinAssetId = skin.Id;
                    profile.StateData.LastSkinSwap = now;
                    await db.SaveChangesAsync(ct);

                    reply = $"{name} equipped {skin.Name}: {buff}.";
                }
            }
        }
        finally
        {
            _dbWriteLock.Release();
        }

        await SendChatAsync(reply, autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    private static KasinoShopProfileAssetDbModel CreateInvestmentAsset(
        ApplicationDbContext db,
        int profileId,
        InvestmentType investmentType,
        string name,
        decimal value,
        DecimalRangeSetting interestRange,
        int maxValueChangeReports,
        DateTimeOffset now)
    {
        var asset = new KasinoShopProfileAssetDbModel
        {
            ProfileId = profileId,
            OriginalValue = value,
            CurrentValue = value,
            Name = name,
            AssetType = AssetType.Investment,
            State = KasinoShopProfileAssetState.None,
            Acquired = now,
            AcquiredUnixEpochSeconds = now.ToUnixTimeSeconds()
        };

        var investment = new KasinoShopProfileAssetInvestmentDbModel
        {
            Asset = asset,
            InvestmentType = investmentType,
            LastInterestCalculation = now,
            InterestRangeMin = interestRange.Min,
            InterestRangeMax = interestRange.Max,
            LastTaxDayCalculated = investmentType == InvestmentType.House ? now : null,
            TaxesOwed = 0m,
            InForeclosure = false
        };

        asset.Investment = investment;
        db.KasinoShopAssets.Add(asset);
        db.KasinoShopInvestments.Add(investment);
        AddValueChangeReport(db, asset, 0m, 0m, now, maxValueChangeReports, "Acquired");
        return asset;
    }

    private static (KasinoShopProfileAssetDbModel Asset, string Tag)? GenerateCaseSkin(
        ApplicationDbContext db,
        int profileId,
        GamblerDbModel gambler,
        decimal casePrice,
        List<CaseOddSettingEntry> caseOdds,
        int caseVariety,
        decimal minBaseValue,
        List<string> skinObjects,
        Dictionary<string, decimal> skinTags,
        Dictionary<string, decimal> skinEmotes,
        DecimalRangeSetting skinInterestRange,
        int maxValueChangeReports,
        DateTimeOffset now)
    {
        if (skinObjects.Count == 0)
            return null;

        var roll = Money.GetRandomDouble(gambler);
        var target = caseOdds.Count > 0 ? casePrice * caseOdds[0].Worth : minBaseValue;
        foreach (var odds in caseOdds)
        {
            target = casePrice * odds.Worth;
            roll -= odds.Chance;
            if (roll < 0) break;
        }

        target *= 0.75m + 0.5m * (decimal)Money.GetRandomDouble(gambler);

        var candidates = skinTags
            .SelectMany(t => skinEmotes, (t, e) => (tag: t.Key, emoji: e.Key, value: Math.Max(minBaseValue, t.Value + e.Value)))
            .Where(s => s.value < 1_000_000m || Math.Abs(skinTags[s.tag]) * 2m >= s.value)
            .OrderBy(s => Math.Abs(s.value - target))
            .Take(Math.Max(1, caseVariety))
            .ToList();

        if (candidates.Count == 0 || skinObjects.Count == 0)
            return null;

        var chosen = candidates[Money.GetRandomNumber(gambler, 0, candidates.Count - 1)];
        var obj = skinObjects[Money.GetRandomNumber(gambler, 0, skinObjects.Count - 1)];
        var color = $"{Money.GetRandomNumber(gambler, 0, 255):X2}{Money.GetRandomNumber(gambler, 0, 255):X2}{Money.GetRandomNumber(gambler, 0, 255):X2}";
        var displayName = $"[color={color}][b][{chosen.emoji}{chosen.tag}]{obj}[/b][/color]";

        var asset = CreateInvestmentAsset(db, profileId, InvestmentType.Skin, displayName, chosen.value, skinInterestRange, maxValueChangeReports, now);
        SetSkinExtra(asset, new SkinExtraData
        {
            ObjectName = obj,
            Tag = chosen.tag,
            Color = color,
            Emoji = chosen.emoji
        });

        return (asset, chosen.tag);
    }
}
