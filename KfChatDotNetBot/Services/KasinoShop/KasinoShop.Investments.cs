using KfChatDotNetBot.Extensions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;
using Microsoft.EntityFrameworkCore;

namespace KfChatDotNetBot.Services;

public partial class KasinoShop
{
    private static List<ShoeOfferModel> RollShoeOffers(GamblerDbModel gambler, ShopSettingsSnapshot settings)
    {
        var offers = new List<ShoeOfferModel>();
        foreach (var brand in Enum.GetValues<ShoeBrand>())
        {
            if (settings.ShoePriceRanges.TryGetValue(brand, out var range))
            {
                var min = (int)Math.Round(range.Min);
                var max = (int)Math.Round(range.Max);
                var price = max >= min ? Money.GetRandomNumber(gambler, min, max) : min;
                offers.Add(new ShoeOfferModel { Brand = brand, Price = price });
            }
        }
        return offers;
    }

    private static bool EnsureShoeMarketFresh(KasinoShopProfileDbModel profile, GamblerDbModel gambler, ShopSettingsSnapshot settings, DateTimeOffset now)
    {
        var sd = profile.StateData;
        var refresh = TimeSpan.FromHours(settings.ShoeMarketRefreshHours);
        if (sd.ShoeMarketOffers.Count == 0 || !sd.ShoeMarketOpened.HasValue || now - sd.ShoeMarketOpened.Value > refresh)
        {
            sd.ShoeMarketOpened = now;
            sd.ShoeMarketOffers = RollShoeOffers(gambler, settings);
            return true;
        }
        return false;
    }

    public async Task PrintInvestmentsAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        foreach (var asset in profile.Assets.Where(a => a.AssetType == AssetType.Investment))
        {
            await ApplyPendingInterestAndTaxesAsync(db, asset, settings, now, ct);
        }
        await db.SaveChangesAsync(ct);

        var investments = profile.Assets
            .Where(a => a.AssetType == AssetType.Investment && a.Investment != null)
            .OrderByDescending(a => a.CurrentValue)
            .ToList();

        if (investments.Count == 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you don't have any investments.", autoDeleteAfter: TimeSpan.FromSeconds(60));
            return;
        }

        var lines = new List<string> { $"{gambler.User.FormatUsername()}'s investments:" };
        for (var i = 0; i < investments.Count; i++)
        {
            lines.Add($"{i + 1}: {FormatAsset(investments[i], settings, now)}");
        }
        await SendChatAsync(string.Join("[br]", lines), autoDeleteAfter: TimeSpan.FromSeconds(60));
    }

    public async Task PrintInvestmentPricesAsync(CancellationToken ct = default)
    {
        var settings = await LoadSettingsAsync(ct);
        var msg = $"Investments for sale:[br]" +
                  $"1: Gold - {await (settings.GoldBasePriceOz / 10m).FormatKasinoCurrencyAsync()} per 1/10 oz ({await settings.GoldBasePriceOz.FormatKasinoCurrencyAsync()}/oz)[br]" +
                  $"2: Silver - {await settings.SilverBasePriceOz.FormatKasinoCurrencyAsync()} per oz[br]" +
                  $"3: House - starting at {await settings.BaseHousePrice.FormatKasinoCurrencyAsync()}";
        await SendChatAsync(msg, autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessInvestmentAsync(GamblerDbModel gambler, int itemIndex, decimal? amount, CancellationToken ct = default)
    {
        if (itemIndex < 1 || itemIndex > 3)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, invalid investment choice. 1 - gold, 2 - silver, 3 - house.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);

        var purchaseAmount = amount ?? itemIndex switch
        {
            1 => settings.GoldBasePriceOz / 10m,
            2 => settings.SilverBasePriceOz,
            3 => settings.BaseHousePrice,
            _ => 0m
        };

        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
        var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);
        if (purchaseAmount > net)
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you can't afford this investment. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var investmentCount = profile.Assets.Count(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType != InvestmentType.House);
        if (investmentCount >= settings.MaxInvestments && itemIndex != 3)
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you already have {settings.MaxInvestments} investments, you couldn't keep track of any more even if you tried.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (itemIndex == 3 && profile.Assets.Any(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.House))
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you already have a house, sell it first if you want a different one.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        InvestmentType invType;
        string name;
        DecimalRangeSetting range;

        switch (itemIndex)
        {
            case 1:
                var tenthGold = settings.GoldBasePriceOz / 10m;
                if (purchaseAmount < tenthGold)
                {
                    await SendChatAsync(
                        $"{gambler.User.FormatUsername()}, you have to buy at least 1/10 oz of gold, currently worth {await settings.GoldBasePriceOz.FormatKasinoCurrencyAsync()} per oz.",
                        autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }
                if (tenthGold > 0 && purchaseAmount % tenthGold != 0)
                {
                    await SendChatAsync($"{gambler.User.FormatUsername()}, you can only buy gold in 1/10oz increments.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }
                var goldForm = Money.GetRandomDouble(gambler) < 0.5 ? "chain" : "coin";
                if (purchaseAmount > settings.GoldBasePriceOz * 10m) goldForm = "bar";
                invType = InvestmentType.Gold;
                name = $"Gold {goldForm}";
                range = settings.GoldInterestRange;
                break;

            case 2:
                if (purchaseAmount < settings.SilverBasePriceOz || (settings.SilverBasePriceOz > 0 && purchaseAmount % settings.SilverBasePriceOz != 0))
                {
                    await SendChatAsync(
                        $"{gambler.User.FormatUsername()}, you can only buy silver in 1oz increments, currently worth {await settings.SilverBasePriceOz.FormatKasinoCurrencyAsync()} per oz.",
                        autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }
                var silverForm = Money.GetRandomDouble(gambler) < 0.5 ? "chain" : "coin";
                if (purchaseAmount > settings.SilverBasePriceOz * 10m) silverForm = "bar";
                invType = InvestmentType.Silver;
                name = $"Silver {silverForm}";
                range = settings.SilverInterestRange;
                break;

            case 3:
                if (purchaseAmount < settings.BaseHousePrice)
                {
                    await SendChatAsync(
                        $"{gambler.User.FormatUsername()}, the cheapest available house is currently worth {await settings.BaseHousePrice.FormatKasinoCurrencyAsync()}.",
                        autoDeleteAfter: TimeSpan.FromSeconds(10));
                    return;
                }
                invType = InvestmentType.House;
                name = purchaseAmount switch
                {
                    var a when a > settings.BaseHousePrice * 10000m => "Private Island",
                    var a when a > settings.BaseHousePrice * 1000m => "Compound",
                    var a when a > settings.BaseHousePrice * 100m => "McMansion",
                    var a when a > settings.BaseHousePrice * 10m => "House",
                    _ => "Crack Shack"
                };
                range = settings.HouseInterestRange;
                break;

            default:
                throw new InvalidOperationException("Unexpected investment choice.");
        }

        var now = DateTimeOffset.UtcNow;
        var asset = CreateInvestmentAsset(db, profile.Id, invType, name, purchaseAmount, range, now, settings);
        profile.KryptoBalance -= purchaseAmount;
        await db.SaveChangesAsync(ct);

        await SendChatAsync(
            $"{gambler.User.FormatUsername()} is the proud new owner of a {asset.Name} worth {await asset.OriginalValue.FormatKasinoCurrencyAsync()}.",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task ProcessStakeAsync(GamblerDbModel gambler, decimal amount, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        var existingStake = profile.Assets.FirstOrDefault(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.Stake);
        if (existingStake != null)
        {
            await ApplyPendingInterestAndTaxesAsync(db, existingStake, settings, now, ct);
            await db.SaveChangesAsync(ct);
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you already have a stake, you can only have one:[br]{FormatAsset(existingStake, settings, now)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var investmentCount = profile.Assets.Count(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType != InvestmentType.House);
        if (investmentCount >= settings.MaxInvestments)
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you already have {settings.MaxInvestments} investments, you couldn't keep track of any more even if you tried.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
        var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);
        if (net < amount)
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you don't have enough krypto to stake {await amount.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (amount < settings.MinStakeAmount)
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you have to stake a minimum of {await settings.MinStakeAmount.FormatKasinoCurrencyAsync()} krypto.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var stake = CreateInvestmentAsset(db, profile.Id, InvestmentType.Stake, "Stake", amount, settings.StakeInterestRange, now, settings);
        profile.KryptoBalance -= amount;
        await db.SaveChangesAsync(ct);

        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, you staked {await amount.FormatKasinoCurrencyAsync()} krypto.[br]{FormatAsset(stake, settings, now)} {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
            autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessUnstakeAsync(GamblerDbModel gambler, decimal? amount, int? stakeId, bool unstakeAll, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;
        var name = gambler.User.FormatUsername();

        if (!unstakeAll && amount is <= 0)
        {
            await SendChatAsync($"{name}, unstake amount must be greater than zero.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var stakes = profile.Assets
            .Where(a => a.AssetType == AssetType.Investment &&
                        a.Investment?.InvestmentType == InvestmentType.Stake &&
                        (!stakeId.HasValue || a.Id == stakeId.Value))
            .ToList();

        if (stakes.Count == 0)
        {
            await SendChatAsync($"{name}, you don't have a matching stake.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var lockDuration = TimeSpan.FromDays(settings.StakeLockDays);
        var unlocked = stakes.Where(s => now - s.Acquired >= lockDuration).ToList();
        if (unlocked.Count == 0)
        {
            await SendChatAsync($"{name}, your stake is still locked. Stakes unlock after {settings.StakeLockDays} days.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var remaining = unstakeAll || !amount.HasValue ? decimal.MaxValue : amount.Value;
        decimal paidOut = 0m;

        foreach (var stake in unlocked)
        {
            if (remaining <= 0) break;
            await ApplyPendingInterestAndTaxesAsync(db, stake, settings, now, ct);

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
                AddValueChangeReport(db, stake, -take, pct, now, settings, "Partial unstake");
            }

            remaining -= take;
            paidOut += take;
        }

        profile.KryptoBalance += paidOut;
        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
        await db.SaveChangesAsync(ct);

        await SendChatAsync(
            $"{name}, you unstaked {await paidOut.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task PrintShoeMarketAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct);
        var now = DateTimeOffset.UtcNow;

        if (EnsureShoeMarketFresh(profile, gambler, settings, now))
        {
            await db.SaveChangesAsync(ct);
        }

        var lines = new List<string> { "Shoes for sale:" };
        for (var i = 0; i < profile.StateData.ShoeMarketOffers.Count; i++)
        {
            var offer = profile.StateData.ShoeMarketOffers[i];
            lines.Add($"{i + 1}: Investment Shoes: {offer.Brand} shoes worth {offer.Price:N2}");
        }
        await SendChatAsync(string.Join("[br]", lines), autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessShoePurchaseAsync(GamblerDbModel gambler, int slot, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        EnsureShoeMarketFresh(profile, gambler, settings, now);

        var investmentCount = profile.Assets.Count(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType != InvestmentType.House);
        if (investmentCount >= settings.MaxInvestments)
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you already have {settings.MaxInvestments} investments, you couldn't keep track of any more even if you tried.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var index = slot - 1;
        if (index < 0 || index >= profile.StateData.ShoeMarketOffers.Count)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, invalid shoe choice. 1 - {profile.StateData.ShoeMarketOffers.Count}", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var offer = profile.StateData.ShoeMarketOffers[index];
        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
        var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);
        if (net < offer.Price)
        {
            await SendChatAsync(
                $"{gambler.User.FormatUsername()}, you don't have enough krypto to buy {offer.Brand} shoes worth {offer.Price:N2}.[br]{await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var shoe = CreateInvestmentAsset(db, profile.Id, InvestmentType.Shoes, $"{offer.Brand} shoes", offer.Price, settings.ShoeInterestRange, now, settings);
        SetShoeExtra(shoe, new ShoeExtraData { Brand = offer.Brand });
        profile.KryptoBalance -= offer.Price;

        // Restock the bought brand with a newly rolled offer
        if (settings.ShoePriceRanges.TryGetValue(offer.Brand, out var range))
        {
            var min = (int)Math.Round(range.Min);
            var max = (int)Math.Round(range.Max);
            var newPrice = max >= min ? Money.GetRandomNumber(gambler, min, max) : min;
            profile.StateData.ShoeMarketOffers[index] = new ShoeOfferModel { Brand = offer.Brand, Price = newPrice };
        }

        await db.SaveChangesAsync(ct);
        await SendChatAsync(
            $"{gambler.User.FormatUsername()} is now the proud owner of a pair of new {offer.Brand} shoes worth {await offer.Price.FormatKasinoCurrencyAsync()}.",
            autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    public async Task PrintCaseAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        var settings = await LoadSettingsAsync(ct);
        await SendChatAsync(
            $"{gambler.User.FormatUsername()}, a case costs {await settings.CasePrice.FormatKasinoCurrencyAsync()} and has a random skin in it. !open case to open one, !my skins to see the skins you have.",
            autoDeleteAfter: TimeSpan.FromSeconds(15));
    }

    public async Task ProcessCaseOpeningAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeLoans: true, includeValueChanges: true);
        var name = gambler.User.FormatUsername();

        var investmentCount = profile.Assets.Count(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType != InvestmentType.House);
        if (investmentCount >= settings.MaxInvestments)
        {
            await SendChatAsync(
                $"{name}, you already have {settings.MaxInvestments} investments, you couldn't keep track of any more even if you tried.",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var outstanding = GetOutstandingLoanBalanceFromLoaded(profile);
        var net = GetNetKryptoBalance(profile.KryptoBalance, outstanding);
        if (net < settings.CasePrice)
        {
            await SendChatAsync(
                $"{name}, you don't have enough krypto to open a case, it costs {await settings.CasePrice.FormatKasinoCurrencyAsync()}. {await FormatBalanceTextAsync(profile.KryptoBalance, outstanding)}",
                autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var generated = GenerateCaseSkin(db, profile.Id, gambler, settings, now);
        if (generated == null)
        {
            await SendChatAsync($"{name}, cases are currently unavailable (no skins configured).", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var (skinAsset, tag) = generated.Value;
        profile.KryptoBalance -= settings.CasePrice;
        await db.SaveChangesAsync(ct);

        var buff = GetSkinBuffText(tag, settings);
        var mult = settings.CasePrice > 0 ? skinAsset.OriginalValue / settings.CasePrice : 0m;
        await SendChatAsync(
            $"{name} opened a case and got {skinAsset.Name} (ID: {skinAsset.Id}) worth {await skinAsset.OriginalValue.FormatKasinoCurrencyAsync()}, {mult:0.##}x what they paid!{(buff == "" ? "" : $"[br]Equip it with !equip {skinAsset.Id}: {buff}.")}",
            autoDeleteAfter: TimeSpan.FromSeconds(30));
    }

    public async Task PrintSkinsAsync(GamblerDbModel gambler, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true, includeValueChanges: true);
        var now = DateTimeOffset.UtcNow;

        var skins = profile.Assets
            .Where(a => a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.Skin)
            .ToList();

        if (skins.Count == 0)
        {
            await SendChatAsync($"{gambler.User.FormatUsername()}, you don't have any skins. !open case to get one.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        foreach (var s in skins)
        {
            await ApplyPendingInterestAndTaxesAsync(db, s, settings, now, ct);
        }
        await db.SaveChangesAsync(ct);

        var lines = new List<string> { $"{gambler.User.FormatUsername()}'s skins:" };
        foreach (var skin in skins.OrderByDescending(s => s.CurrentValue))
        {
            var extra = GetSkinExtra(skin);
            var buff = extra != null ? GetSkinBuffText(extra.Tag, settings) : "";
            var equipped = profile.StateData.EquippedSkinAssetId == skin.Id ? "(equipped) " : "";
            lines.Add($"{equipped}{skin.Name} (ID: {skin.Id}) worth {await skin.CurrentValue.FormatKasinoCurrencyAsync()} - {(buff == "" ? "no buff" : buff)}");
        }
        lines.Add("!equip <id> to equip one.");
        await SendChatAsync(string.Join("[br]", lines), autoDeleteAfter: TimeSpan.FromSeconds(30));
    }

    public async Task ProcessEquipSkinAsync(GamblerDbModel gambler, int skinId, CancellationToken ct = default)
    {
        await using var db = new ApplicationDbContext();
        var settings = await LoadSettingsAsync(ct);
        var profile = await LoadOrCreateProfileAsync(db, gambler, settings, ct, includeAssets: true);
        var name = gambler.User.FormatUsername();
        var now = DateTimeOffset.UtcNow;

        var skin = profile.Assets.FirstOrDefault(a =>
            a.Id == skinId && a.AssetType == AssetType.Investment && a.Investment?.InvestmentType == InvestmentType.Skin);

        if (skin == null)
        {
            await SendChatAsync($"{name}, you don't have a skin with id {skinId}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (profile.StateData.EquippedSkinAssetId == skin.Id)
        {
            await SendChatAsync($"{name}, that skin is already equipped.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        var extra = GetSkinExtra(skin);
        var buff = extra != null ? GetSkinBuffText(extra.Tag, settings) : "";
        if (buff == "")
        {
            await SendChatAsync($"{name}, {skin.Name} doesn't do anything, so there's no point in equipping it.", autoDeleteAfter: TimeSpan.FromSeconds(10));
            return;
        }

        if (profile.StateData.LastSkinSwap.HasValue)
        {
            var canSwapAt = profile.StateData.LastSkinSwap.Value + TimeSpan.FromHours(settings.SkinSwapCooldownHours);
            if (now < canSwapAt)
            {
                await SendChatAsync($"{name}, you can't equip another skin for {FormatTimeLeft(canSwapAt)}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
                return;
            }
        }

        foreach (var existing in profile.Assets.Where(a => a.State.HasFlag(KasinoShopProfileAssetState.IsEquipped)))
        {
            existing.State &= ~KasinoShopProfileAssetState.IsEquipped;
        }

        skin.State |= KasinoShopProfileAssetState.IsEquipped;
        profile.StateData.EquippedSkinAssetId = skin.Id;
        profile.StateData.LastSkinSwap = now;
        await db.SaveChangesAsync(ct);

        await SendChatAsync($"{name} equipped {skin.Name}: {buff}.", autoDeleteAfter: TimeSpan.FromSeconds(10));
    }

    private static KasinoShopProfileAssetDbModel CreateInvestmentAsset(
        ApplicationDbContext db,
        int profileId,
        InvestmentType investmentType,
        string name,
        decimal value,
        DecimalRangeSetting interestRange,
        DateTimeOffset now,
        ShopSettingsSnapshot settings)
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
        AddValueChangeReport(db, asset, 0m, 0m, now, settings, "Acquired");
        return asset;
    }

    private static (KasinoShopProfileAssetDbModel Asset, string Tag)? GenerateCaseSkin(
        ApplicationDbContext db,
        int profileId,
        GamblerDbModel gambler,
        ShopSettingsSnapshot settings,
        DateTimeOffset now)
    {
        if (settings.CsSkinObjects.Count == 0)
            return null;

        var roll = Money.GetRandomDouble(gambler);
        var target = settings.CaseOdds.Count > 0 ? settings.CasePrice * settings.CaseOdds[0].Worth : settings.CsSkinMinBaseValue;
        foreach (var odds in settings.CaseOdds)
        {
            target = settings.CasePrice * odds.Worth;
            roll -= odds.Chance;
            if (roll < 0) break;
        }

        target *= 0.75m + 0.5m * (decimal)Money.GetRandomDouble(gambler);

        var candidates = settings.CsSkinTags
            .SelectMany(t => settings.CsSkinEmotes, (t, e) => (tag: t.Key, emoji: e.Key, value: Math.Max(settings.CsSkinMinBaseValue, t.Value + e.Value)))
            .Where(s => s.value < 1_000_000m || Math.Abs(settings.CsSkinTags[s.tag]) * 2m >= s.value)
            .OrderBy(s => Math.Abs(s.value - target))
            .Take(Math.Max(1, settings.CaseVariety))
            .ToList();

        if (candidates.Count == 0 || settings.CsSkinObjects.Count == 0)
            return null;

        var chosen = candidates[Money.GetRandomNumber(gambler, 0, candidates.Count - 1)];
        var obj = settings.CsSkinObjects[Money.GetRandomNumber(gambler, 0, settings.CsSkinObjects.Count - 1)];
        var color = $"{Money.GetRandomNumber(gambler, 0, 255):X2}{Money.GetRandomNumber(gambler, 0, 255):X2}{Money.GetRandomNumber(gambler, 0, 255):X2}";
        var displayName = $"[color={color}][b][{chosen.emoji}{chosen.tag}]{obj}[/b][/color]";

        var asset = CreateInvestmentAsset(db, profileId, InvestmentType.Skin, displayName, chosen.value, settings.SkinInterestRange, now, settings);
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
