using System.Globalization;
using System.Text.Json;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Settings;

namespace KfChatDotNetBot.Services;

public partial class KasinoShop
{
    private static readonly string[] AllSettingKeys =
    [
        BuiltIn.Keys.KasinoShopStartupDelaySeconds,
        BuiltIn.Keys.KasinoShopTaxCheckIntervalHours,
        BuiltIn.Keys.KasinoShopPsychosisPollMinutes,
        BuiltIn.Keys.KasinoShopRiggingLeverReturnMinutes,
        BuiltIn.Keys.KasinoShopRiggingSwitchLow,
        BuiltIn.Keys.KasinoShopRiggingSwitchHigh,
        BuiltIn.Keys.KasinoShopRiggingDialStep,
        BuiltIn.Keys.KasinoShopRiggingKeypadNegativeOffset,
        BuiltIn.Keys.KasinoShopWeedNugMinutes,
        BuiltIn.Keys.KasinoShopWeedNugEarnIntervalMinutes,
        BuiltIn.Keys.KasinoShopWeedPricePerHour,
        BuiltIn.Keys.KasinoShopWeedMaxHours,
        BuiltIn.Keys.KasinoShopWeedCalm,
        BuiltIn.Keys.KasinoShopWeedWinRateBonus,
        BuiltIn.Keys.KasinoShopLoanInterestMultiplier,
        BuiltIn.Keys.KasinoShopLoanKreditPenaltyRatio,
        BuiltIn.Keys.KasinoShopLoanRepaymentKreditRatio,
        BuiltIn.Keys.KasinoShopDefaultKreditScore,
        BuiltIn.Keys.KasinoShopMinimumLoan,
        BuiltIn.Keys.KasinoShopMinWithdrawAmount,
        BuiltIn.Keys.KasinoShopSmashablePrice,
        BuiltIn.Keys.KasinoShopMaxInvestments,
        BuiltIn.Keys.KasinoShopMaxCarsWithHouse,
        BuiltIn.Keys.KasinoShopWorkShiftHours,
        BuiltIn.Keys.KasinoShopJuicerKreditRatio,
        BuiltIn.Keys.KasinoShopMinStakeAmount,
        BuiltIn.Keys.KasinoShopStakeLockDays,
        BuiltIn.Keys.KasinoShopMetalSellCooldownDays,
        BuiltIn.Keys.KasinoShopAssetSaleFee,
        BuiltIn.Keys.KasinoShopCrackPrice,
        BuiltIn.Keys.KasinoShopCrackDurationMinutes,
        BuiltIn.Keys.KasinoShopCrackWinRateBonus,
        BuiltIn.Keys.KasinoShopMaxCrackStack,
        BuiltIn.Keys.KasinoShopWithdrawalPerTolerance,
        BuiltIn.Keys.KasinoShopMaxWithdrawal,
        BuiltIn.Keys.KasinoShopCrackImageUrl,
        BuiltIn.Keys.KasinoShopHouseTaxIntervalDays,
        BuiltIn.Keys.KasinoShopHouseTaxRate,
        BuiltIn.Keys.KasinoShopHouseForeclosureRatio,
        BuiltIn.Keys.KasinoShopHouseTaxWarnRatio,
        BuiltIn.Keys.KasinoShopMaxValueChangeReports,
        BuiltIn.Keys.KasinoShopShoeMarketRefreshHours,
        BuiltIn.Keys.KasinoShopRehabDaysPerDose,
        BuiltIn.Keys.KasinoShopMinRehabDays,
        BuiltIn.Keys.KasinoShopPsychosisRehabDays,
        BuiltIn.Keys.KasinoShopRehabNetWorthPercent,
        BuiltIn.Keys.KasinoShopMinRehabPrice,
        BuiltIn.Keys.KasinoShopAllowRelapse,
        BuiltIn.Keys.KasinoShopRelapsePriceMultiplier,
        BuiltIn.Keys.KasinoShopPsychosisAnnounceHours,
        BuiltIn.Keys.KasinoShopPsychosisBigLossSmashChance,
        BuiltIn.Keys.KasinoShopPsychosisSmashChance,
        BuiltIn.Keys.KasinoShopPsychosisSafeTolerance,
        BuiltIn.Keys.KasinoShopPsychosisChancePerDose,
        BuiltIn.Keys.KasinoShopPsychosisClearDays,
        BuiltIn.Keys.KasinoShopPsychosisStartStrength,
        BuiltIn.Keys.KasinoShopPsychosisStrengthPerFlip,
        BuiltIn.Keys.KasinoShopPsychosisMaxStrength,
        BuiltIn.Keys.KasinoShopPsychosisHighFlipChance,
        BuiltIn.Keys.KasinoShopPsychosisStartLowFlipChance,
        BuiltIn.Keys.KasinoShopPsychosisLowFlipLossPerDay,
        BuiltIn.Keys.KasinoShopPsychosisMinLowFlipChance,
        BuiltIn.Keys.KasinoShopPsychosisFlipQuoteChance,
        BuiltIn.Keys.KasinoShopPsychosisLossQuoteChance,
        BuiltIn.Keys.KasinoShopPsychosisUsualBetSpeed,
        BuiltIn.Keys.KasinoShopPsychosisMinPatience,
        BuiltIn.Keys.KasinoShopPsychosisMaxPatience,
        BuiltIn.Keys.KasinoShopPsychosisTinyBetRatio,
        BuiltIn.Keys.KasinoShopPsychosisBaitPerBet,
        BuiltIn.Keys.KasinoShopPsychosisMaxBait,
        BuiltIn.Keys.KasinoShopPsychosisDeepDays,
        BuiltIn.Keys.KasinoShopWhisperStartChance,
        BuiltIn.Keys.KasinoShopWhisperDeepChance,
        BuiltIn.Keys.KasinoShopWhisperStartSinister,
        BuiltIn.Keys.KasinoShopWhisperDeepSinister,
        BuiltIn.Keys.KasinoShopWhisperDarkest,
        BuiltIn.Keys.KasinoShopCasePrice,
        BuiltIn.Keys.KasinoShopCaseVariety,
        BuiltIn.Keys.KasinoShopSkinSwapCooldownHours,
        BuiltIn.Keys.KasinoShopCsSkinMinBaseValue,
        BuiltIn.Keys.KasinoShopBadPressXpLoss,
        BuiltIn.Keys.KasinoShopBadPressCooldownHours,
        BuiltIn.Keys.KasinoShopApologyTourXpShare,
        BuiltIn.Keys.KasinoShopCarWreckChance,
        BuiltIn.Keys.KasinoShopCarWreckChanceFromWear,
        BuiltIn.Keys.KasinoShopCarWreckChanceOnCrack,
        BuiltIn.Keys.KasinoShopBegDurationMinutes,
        BuiltIn.Keys.KasinoShopGoldBasePriceOz,
        BuiltIn.Keys.KasinoShopSilverBasePriceOz,
        BuiltIn.Keys.KasinoShopBaseHousePrice,
        BuiltIn.Keys.KasinoShopPsychosisSayings,
        BuiltIn.Keys.KasinoShopNextBetWhispers,
        BuiltIn.Keys.KasinoShopSinisterWhispers,
        BuiltIn.Keys.KasinoShopDarkestWhispers,
        BuiltIn.Keys.KasinoShopCaseOdds,
        BuiltIn.Keys.KasinoShopSkinBuffs,
        BuiltIn.Keys.KasinoShopSponsorLevels,
        BuiltIn.Keys.KasinoShopShoeInterestRange,
        BuiltIn.Keys.KasinoShopSkinInterestRange,
        BuiltIn.Keys.KasinoShopGoldInterestRange,
        BuiltIn.Keys.KasinoShopSilverInterestRange,
        BuiltIn.Keys.KasinoShopHouseInterestRange,
        BuiltIn.Keys.KasinoShopStakeInterestRange,
        BuiltIn.Keys.KasinoShopCarPrices,
        BuiltIn.Keys.KasinoShopCsSkinObjects,
        BuiltIn.Keys.KasinoShopCsSkinTags,
        BuiltIn.Keys.KasinoShopCsSkinEmotes,
        BuiltIn.Keys.KasinoShopShoePriceRanges,
        BuiltIn.Keys.KasinoShopSmashCarousel
    ];

    private sealed class ShopSettingsSnapshot
    {
        public int StartupDelaySeconds { get; init; }
        public double TaxCheckIntervalHours { get; init; }
        public double PsychosisPollMinutes { get; init; }
        public double RiggingLeverReturnMinutes { get; init; }
        public decimal RiggingSwitchLow { get; init; }
        public decimal RiggingSwitchHigh { get; init; }
        public decimal RiggingDialStep { get; init; }
        public decimal RiggingKeypadNegativeOffset { get; init; }
        public double WeedNugMinutes { get; init; }
        public double WeedNugEarnIntervalMinutes { get; init; }
        public decimal WeedPricePerHour { get; init; }
        public double WeedMaxHours { get; init; }
        public double WeedCalm { get; init; }
        public decimal WeedWinRateBonus { get; init; }
        public decimal LoanInterestMultiplier { get; init; }
        public decimal LoanKreditPenaltyRatio { get; init; }
        public decimal LoanRepaymentKreditRatio { get; init; }
        public decimal DefaultKreditScore { get; init; }
        public decimal MinimumLoan { get; init; }
        public decimal MinWithdrawAmount { get; init; }
        public decimal SmashablePrice { get; init; }
        public int MaxInvestments { get; init; }
        public int MaxCarsWithHouse { get; init; }
        public double WorkShiftHours { get; init; }
        public decimal JuicerKreditRatio { get; init; }
        public decimal MinStakeAmount { get; init; }
        public int StakeLockDays { get; init; }
        public int MetalSellCooldownDays { get; init; }
        public decimal AssetSaleFee { get; init; }
        public decimal CrackPrice { get; init; }
        public double CrackDurationMinutes { get; init; }
        public decimal CrackWinRateBonus { get; init; }
        public int MaxCrackStack { get; init; }
        public decimal WithdrawalPerTolerance { get; init; }
        public decimal MaxWithdrawal { get; init; }
        public string CrackImageUrl { get; init; } = "";
        public double HouseTaxIntervalDays { get; init; }
        public decimal HouseTaxRate { get; init; }
        public decimal HouseForeclosureRatio { get; init; }
        public decimal HouseTaxWarnRatio { get; init; }
        public int MaxValueChangeReports { get; init; }
        public double ShoeMarketRefreshHours { get; init; }
        public double RehabDaysPerDose { get; init; }
        public double MinRehabDays { get; init; }
        public double PsychosisRehabDays { get; init; }
        public decimal RehabNetWorthPercent { get; init; }
        public decimal MinRehabPrice { get; init; }
        public bool AllowRelapse { get; init; }
        public decimal RelapsePriceMultiplier { get; init; }
        public double PsychosisAnnounceHours { get; init; }
        public double PsychosisBigLossSmashChance { get; init; }
        public double PsychosisSmashChance { get; init; }
        public int PsychosisSafeTolerance { get; init; }
        public double PsychosisChancePerDose { get; init; }
        public double PsychosisClearDays { get; init; }
        public decimal PsychosisStartStrength { get; init; }
        public decimal PsychosisStrengthPerFlip { get; init; }
        public decimal PsychosisMaxStrength { get; init; }
        public double PsychosisHighFlipChance { get; init; }
        public double PsychosisStartLowFlipChance { get; init; }
        public double PsychosisLowFlipLossPerDay { get; init; }
        public double PsychosisMinLowFlipChance { get; init; }
        public double PsychosisFlipQuoteChance { get; init; }
        public double PsychosisLossQuoteChance { get; init; }
        public decimal PsychosisUsualBetSpeed { get; init; }
        public double PsychosisMinPatience { get; init; }
        public double PsychosisMaxPatience { get; init; }
        public decimal PsychosisTinyBetRatio { get; init; }
        public double PsychosisBaitPerBet { get; init; }
        public double PsychosisMaxBait { get; init; }
        public double PsychosisDeepDays { get; init; }
        public double WhisperStartChance { get; init; }
        public double WhisperDeepChance { get; init; }
        public double WhisperStartSinister { get; init; }
        public double WhisperDeepSinister { get; init; }
        public double WhisperDarkest { get; init; }
        public decimal CasePrice { get; init; }
        public int CaseVariety { get; init; }
        public double SkinSwapCooldownHours { get; init; }
        public decimal CsSkinMinBaseValue { get; init; }
        public decimal BadPressXpLoss { get; init; }
        public double BadPressCooldownHours { get; init; }
        public decimal ApologyTourXpShare { get; init; }
        public double CarWreckChance { get; init; }
        public double CarWreckChanceFromWear { get; init; }
        public double CarWreckChanceOnCrack { get; init; }
        public double BegDurationMinutes { get; init; }
        public decimal GoldBasePriceOz { get; init; }
        public decimal SilverBasePriceOz { get; init; }
        public decimal BaseHousePrice { get; init; }

        public List<string> PsychosisSayings { get; init; } = [];
        public List<WhisperSettingEntry> NextBetWhispers { get; init; } = [];
        public List<WhisperSettingEntry> SinisterWhispers { get; init; } = [];
        public List<WhisperSettingEntry> DarkestWhispers { get; init; } = [];
        public List<CaseOddSettingEntry> CaseOdds { get; init; } = [];
        public Dictionary<string, SkinBuffSettingEntry> SkinBuffs { get; init; } = new();
        public List<SponsorLevelSettingEntry> SponsorLevels { get; init; } = [];
        public DecimalRangeSetting ShoeInterestRange { get; init; } = new();
        public DecimalRangeSetting SkinInterestRange { get; init; } = new();
        public DecimalRangeSetting GoldInterestRange { get; init; } = new();
        public DecimalRangeSetting SilverInterestRange { get; init; } = new();
        public DecimalRangeSetting HouseInterestRange { get; init; } = new();
        public DecimalRangeSetting StakeInterestRange { get; init; } = new();
        public Dictionary<Cars, decimal> CarPrices { get; init; } = new();
        public List<string> CsSkinObjects { get; init; } = [];
        public Dictionary<string, decimal> CsSkinTags { get; init; } = new();
        public Dictionary<string, decimal> CsSkinEmotes { get; init; } = new();
        public Dictionary<ShoeBrand, ShoePriceRangeSetting> ShoePriceRanges { get; init; } = new();
        public List<string> SmashCarousel { get; init; } = [];
    }

    private static async Task<ShopSettingsSnapshot> LoadSettingsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var s = await SettingsProvider.GetMultipleValuesAsync(AllSettingKeys);

        return new ShopSettingsSnapshot
        {
            StartupDelaySeconds = ParseInt(s, BuiltIn.Keys.KasinoShopStartupDelaySeconds),
            TaxCheckIntervalHours = ParseDouble(s, BuiltIn.Keys.KasinoShopTaxCheckIntervalHours),
            PsychosisPollMinutes = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisPollMinutes),
            RiggingLeverReturnMinutes = ParseDouble(s, BuiltIn.Keys.KasinoShopRiggingLeverReturnMinutes),
            RiggingSwitchLow = ParseDecimal(s, BuiltIn.Keys.KasinoShopRiggingSwitchLow),
            RiggingSwitchHigh = ParseDecimal(s, BuiltIn.Keys.KasinoShopRiggingSwitchHigh),
            RiggingDialStep = ParseDecimal(s, BuiltIn.Keys.KasinoShopRiggingDialStep),
            RiggingKeypadNegativeOffset = ParseDecimal(s, BuiltIn.Keys.KasinoShopRiggingKeypadNegativeOffset),
            WeedNugMinutes = ParseDouble(s, BuiltIn.Keys.KasinoShopWeedNugMinutes),
            WeedNugEarnIntervalMinutes = ParseDouble(s, BuiltIn.Keys.KasinoShopWeedNugEarnIntervalMinutes),
            WeedPricePerHour = ParseDecimal(s, BuiltIn.Keys.KasinoShopWeedPricePerHour),
            WeedMaxHours = ParseDouble(s, BuiltIn.Keys.KasinoShopWeedMaxHours),
            WeedCalm = ParseDouble(s, BuiltIn.Keys.KasinoShopWeedCalm),
            WeedWinRateBonus = ParseDecimal(s, BuiltIn.Keys.KasinoShopWeedWinRateBonus),
            LoanInterestMultiplier = ParseDecimal(s, BuiltIn.Keys.KasinoShopLoanInterestMultiplier),
            LoanKreditPenaltyRatio = ParseDecimal(s, BuiltIn.Keys.KasinoShopLoanKreditPenaltyRatio),
            LoanRepaymentKreditRatio = ParseDecimal(s, BuiltIn.Keys.KasinoShopLoanRepaymentKreditRatio),
            DefaultKreditScore = ParseDecimal(s, BuiltIn.Keys.KasinoShopDefaultKreditScore),
            MinimumLoan = ParseDecimal(s, BuiltIn.Keys.KasinoShopMinimumLoan),
            MinWithdrawAmount = ParseDecimal(s, BuiltIn.Keys.KasinoShopMinWithdrawAmount),
            SmashablePrice = ParseDecimal(s, BuiltIn.Keys.KasinoShopSmashablePrice),
            MaxInvestments = ParseInt(s, BuiltIn.Keys.KasinoShopMaxInvestments),
            MaxCarsWithHouse = ParseInt(s, BuiltIn.Keys.KasinoShopMaxCarsWithHouse),
            WorkShiftHours = ParseDouble(s, BuiltIn.Keys.KasinoShopWorkShiftHours),
            JuicerKreditRatio = ParseDecimal(s, BuiltIn.Keys.KasinoShopJuicerKreditRatio),
            MinStakeAmount = ParseDecimal(s, BuiltIn.Keys.KasinoShopMinStakeAmount),
            StakeLockDays = ParseInt(s, BuiltIn.Keys.KasinoShopStakeLockDays),
            MetalSellCooldownDays = ParseInt(s, BuiltIn.Keys.KasinoShopMetalSellCooldownDays),
            AssetSaleFee = ParseDecimal(s, BuiltIn.Keys.KasinoShopAssetSaleFee),
            CrackPrice = ParseDecimal(s, BuiltIn.Keys.KasinoShopCrackPrice),
            CrackDurationMinutes = ParseDouble(s, BuiltIn.Keys.KasinoShopCrackDurationMinutes),
            CrackWinRateBonus = ParseDecimal(s, BuiltIn.Keys.KasinoShopCrackWinRateBonus),
            MaxCrackStack = ParseInt(s, BuiltIn.Keys.KasinoShopMaxCrackStack),
            WithdrawalPerTolerance = ParseDecimal(s, BuiltIn.Keys.KasinoShopWithdrawalPerTolerance),
            MaxWithdrawal = ParseDecimal(s, BuiltIn.Keys.KasinoShopMaxWithdrawal),
            CrackImageUrl = s[BuiltIn.Keys.KasinoShopCrackImageUrl].Value ?? "",
            HouseTaxIntervalDays = ParseDouble(s, BuiltIn.Keys.KasinoShopHouseTaxIntervalDays),
            HouseTaxRate = ParseDecimal(s, BuiltIn.Keys.KasinoShopHouseTaxRate),
            HouseForeclosureRatio = ParseDecimal(s, BuiltIn.Keys.KasinoShopHouseForeclosureRatio),
            HouseTaxWarnRatio = ParseDecimal(s, BuiltIn.Keys.KasinoShopHouseTaxWarnRatio),
            MaxValueChangeReports = ParseInt(s, BuiltIn.Keys.KasinoShopMaxValueChangeReports),
            ShoeMarketRefreshHours = ParseDouble(s, BuiltIn.Keys.KasinoShopShoeMarketRefreshHours),
            RehabDaysPerDose = ParseDouble(s, BuiltIn.Keys.KasinoShopRehabDaysPerDose),
            MinRehabDays = ParseDouble(s, BuiltIn.Keys.KasinoShopMinRehabDays),
            PsychosisRehabDays = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisRehabDays),
            RehabNetWorthPercent = ParseDecimal(s, BuiltIn.Keys.KasinoShopRehabNetWorthPercent),
            MinRehabPrice = ParseDecimal(s, BuiltIn.Keys.KasinoShopMinRehabPrice),
            AllowRelapse = ParseBool(s, BuiltIn.Keys.KasinoShopAllowRelapse),
            RelapsePriceMultiplier = ParseDecimal(s, BuiltIn.Keys.KasinoShopRelapsePriceMultiplier),
            PsychosisAnnounceHours = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisAnnounceHours),
            PsychosisBigLossSmashChance = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisBigLossSmashChance),
            PsychosisSmashChance = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisSmashChance),
            PsychosisSafeTolerance = ParseInt(s, BuiltIn.Keys.KasinoShopPsychosisSafeTolerance),
            PsychosisChancePerDose = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisChancePerDose),
            PsychosisClearDays = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisClearDays),
            PsychosisStartStrength = ParseDecimal(s, BuiltIn.Keys.KasinoShopPsychosisStartStrength),
            PsychosisStrengthPerFlip = ParseDecimal(s, BuiltIn.Keys.KasinoShopPsychosisStrengthPerFlip),
            PsychosisMaxStrength = ParseDecimal(s, BuiltIn.Keys.KasinoShopPsychosisMaxStrength),
            PsychosisHighFlipChance = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisHighFlipChance),
            PsychosisStartLowFlipChance = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisStartLowFlipChance),
            PsychosisLowFlipLossPerDay = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisLowFlipLossPerDay),
            PsychosisMinLowFlipChance = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisMinLowFlipChance),
            PsychosisFlipQuoteChance = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisFlipQuoteChance),
            PsychosisLossQuoteChance = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisLossQuoteChance),
            PsychosisUsualBetSpeed = ParseDecimal(s, BuiltIn.Keys.KasinoShopPsychosisUsualBetSpeed),
            PsychosisMinPatience = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisMinPatience),
            PsychosisMaxPatience = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisMaxPatience),
            PsychosisTinyBetRatio = ParseDecimal(s, BuiltIn.Keys.KasinoShopPsychosisTinyBetRatio),
            PsychosisBaitPerBet = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisBaitPerBet),
            PsychosisMaxBait = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisMaxBait),
            PsychosisDeepDays = ParseDouble(s, BuiltIn.Keys.KasinoShopPsychosisDeepDays),
            WhisperStartChance = ParseDouble(s, BuiltIn.Keys.KasinoShopWhisperStartChance),
            WhisperDeepChance = ParseDouble(s, BuiltIn.Keys.KasinoShopWhisperDeepChance),
            WhisperStartSinister = ParseDouble(s, BuiltIn.Keys.KasinoShopWhisperStartSinister),
            WhisperDeepSinister = ParseDouble(s, BuiltIn.Keys.KasinoShopWhisperDeepSinister),
            WhisperDarkest = ParseDouble(s, BuiltIn.Keys.KasinoShopWhisperDarkest),
            CasePrice = ParseDecimal(s, BuiltIn.Keys.KasinoShopCasePrice),
            CaseVariety = ParseInt(s, BuiltIn.Keys.KasinoShopCaseVariety),
            SkinSwapCooldownHours = ParseDouble(s, BuiltIn.Keys.KasinoShopSkinSwapCooldownHours),
            CsSkinMinBaseValue = ParseDecimal(s, BuiltIn.Keys.KasinoShopCsSkinMinBaseValue),
            BadPressXpLoss = ParseDecimal(s, BuiltIn.Keys.KasinoShopBadPressXpLoss),
            BadPressCooldownHours = ParseDouble(s, BuiltIn.Keys.KasinoShopBadPressCooldownHours),
            ApologyTourXpShare = ParseDecimal(s, BuiltIn.Keys.KasinoShopApologyTourXpShare),
            CarWreckChance = ParseDouble(s, BuiltIn.Keys.KasinoShopCarWreckChance),
            CarWreckChanceFromWear = ParseDouble(s, BuiltIn.Keys.KasinoShopCarWreckChanceFromWear),
            CarWreckChanceOnCrack = ParseDouble(s, BuiltIn.Keys.KasinoShopCarWreckChanceOnCrack),
            BegDurationMinutes = ParseDouble(s, BuiltIn.Keys.KasinoShopBegDurationMinutes),
            GoldBasePriceOz = ParseDecimal(s, BuiltIn.Keys.KasinoShopGoldBasePriceOz),
            SilverBasePriceOz = ParseDecimal(s, BuiltIn.Keys.KasinoShopSilverBasePriceOz),
            BaseHousePrice = ParseDecimal(s, BuiltIn.Keys.KasinoShopBaseHousePrice),
            PsychosisSayings = ParseJson<List<string>>(s, BuiltIn.Keys.KasinoShopPsychosisSayings) ?? [],
            NextBetWhispers = ParseJson<List<WhisperSettingEntry>>(s, BuiltIn.Keys.KasinoShopNextBetWhispers) ?? [],
            SinisterWhispers = ParseJson<List<WhisperSettingEntry>>(s, BuiltIn.Keys.KasinoShopSinisterWhispers) ?? [],
            DarkestWhispers = ParseJson<List<WhisperSettingEntry>>(s, BuiltIn.Keys.KasinoShopDarkestWhispers) ?? [],
            CaseOdds = ParseJson<List<CaseOddSettingEntry>>(s, BuiltIn.Keys.KasinoShopCaseOdds) ?? [],
            SkinBuffs = ParseJson<Dictionary<string, SkinBuffSettingEntry>>(s, BuiltIn.Keys.KasinoShopSkinBuffs) ?? new(),
            SponsorLevels = ParseJson<List<SponsorLevelSettingEntry>>(s, BuiltIn.Keys.KasinoShopSponsorLevels) ?? [],
            ShoeInterestRange = ParseJson<DecimalRangeSetting>(s, BuiltIn.Keys.KasinoShopShoeInterestRange) ?? new(),
            SkinInterestRange = ParseJson<DecimalRangeSetting>(s, BuiltIn.Keys.KasinoShopSkinInterestRange) ?? new(),
            GoldInterestRange = ParseJson<DecimalRangeSetting>(s, BuiltIn.Keys.KasinoShopGoldInterestRange) ?? new(),
            SilverInterestRange = ParseJson<DecimalRangeSetting>(s, BuiltIn.Keys.KasinoShopSilverInterestRange) ?? new(),
            HouseInterestRange = ParseJson<DecimalRangeSetting>(s, BuiltIn.Keys.KasinoShopHouseInterestRange) ?? new(),
            StakeInterestRange = ParseJson<DecimalRangeSetting>(s, BuiltIn.Keys.KasinoShopStakeInterestRange) ?? new(),
            CarPrices = ParseJson<Dictionary<Cars, decimal>>(s, BuiltIn.Keys.KasinoShopCarPrices) ?? new(),
            CsSkinObjects = ParseJson<List<string>>(s, BuiltIn.Keys.KasinoShopCsSkinObjects) ?? [],
            CsSkinTags = ParseJson<Dictionary<string, decimal>>(s, BuiltIn.Keys.KasinoShopCsSkinTags) ?? new(),
            CsSkinEmotes = ParseJson<Dictionary<string, decimal>>(s, BuiltIn.Keys.KasinoShopCsSkinEmotes) ?? new(),
            ShoePriceRanges = ParseJson<Dictionary<ShoeBrand, ShoePriceRangeSetting>>(s, BuiltIn.Keys.KasinoShopShoePriceRanges) ?? new(),
            SmashCarousel = ParseJson<List<string>>(s, BuiltIn.Keys.KasinoShopSmashCarousel) ?? []
        };
    }

    private static decimal ParseDecimal(Dictionary<string, Setting> settings, string key)
    {
        var raw = settings[key].Value;
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException($"Setting '{key}' is empty.");
        return decimal.Parse(raw, NumberStyles.Number, CultureInfo.InvariantCulture);
    }

    private static double ParseDouble(Dictionary<string, Setting> settings, string key)
    {
        var raw = settings[key].Value;
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException($"Setting '{key}' is empty.");
        return double.Parse(raw, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
    }

    private static int ParseInt(Dictionary<string, Setting> settings, string key)
    {
        var raw = settings[key].Value;
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException($"Setting '{key}' is empty.");
        return int.Parse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static bool ParseBool(Dictionary<string, Setting> settings, string key)
    {
        var raw = settings[key].Value;
        return bool.TryParse(raw, out var value) && value;
    }

    private static T? ParseJson<T>(Dictionary<string, Setting> settings, string key)
    {
        var raw = settings[key].Value;
        if (string.IsNullOrWhiteSpace(raw)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(raw, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Failed to deserialize JSON setting '{key}'.", ex);
        }
    }

    public async Task<decimal> GetMinimumWithdrawAsync(CancellationToken ct = default)
    {
        var s = await SettingsProvider.GetValueAsync(BuiltIn.Keys.KasinoShopMinWithdrawAmount);
        return decimal.Parse(s.Value ?? "0", NumberStyles.Number, CultureInfo.InvariantCulture);
    }
}
