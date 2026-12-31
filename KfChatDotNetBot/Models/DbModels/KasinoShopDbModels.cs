using System.ComponentModel.DataAnnotations.Schema;
using KfChatDotNetBot.Models;

namespace KfChatDotNetBot.Models.DbModels;

public class KasinoShopProfileDbModel
{
    /// <summary>
    /// ID for the database row
    /// </summary>
    public int Id { get; set; }
    /// <summary>
    /// Foreign key to the owning user
    /// </summary>
    public int UserId { get; set; }
    /// <summary>
    /// Shop profiles belong to a user, not their gambler ID
    /// they persist even if the user abandons their profile
    /// </summary>
    public UserDbModel User { get; set; } = null!;
    /// <summary>
    /// Last known gambler entity ID associated with this profile
    /// </summary>
    public int? LastGamblerId { get; set; }
    /// <summary>
    /// Configured shop difficulty preset for this profile
    /// </summary>
    public string Difficulty { get; set; } = "";
    /// <summary>
    /// Assets held by this profile
    /// </summary>
    public List<KasinoShopProfileAssetDbModel> Assets { get; set; } = new();
    /// <summary>
    /// Loans taken out by this profile
    /// </summary>
    [InverseProperty(nameof(KasinoShopProfileLoanDbModel.Borrower))]
    public List<KasinoShopProfileLoanDbModel> LoansTaken { get; set; } = new();
    /// <summary>
    /// Loans owed to this profile
    /// </summary>
    [InverseProperty(nameof(KasinoShopProfileLoanDbModel.Lender))]
    public List<KasinoShopProfileLoanDbModel> LoansOwed { get; set; } = new();
    /// <summary>
    /// State of the profile
    /// </summary>
    public KasinoShopProfileStateFlags State { get; set; } = KasinoShopProfileStateFlags.None;
    /// <summary>
    /// JSON object containing data related to the above states
    /// </summary>
    public KasinoShopProfileStateDataModel StateData { get; set; } = new();
    /// <summary>
    /// Profile balance in the "Krypto" currency
    /// </summary>
    public decimal KryptoBalance { get; set; }
}

// Note this is serialized to JSON by Entity Framework via OwnsOne(...).ToJson()
// Avoid Dictionary properties here; use List<T> owned collections instead
public class KasinoShopProfileStateDataModel
{
    /// <summary>
    /// Profile credit score for determining creditworthiness etc.
    /// </summary>
    public decimal KreditScore { get; set; } = 1000m;
    /// <summary>
    /// Amount this user has wagered towards their sponsor requirement
    /// </summary>
    public decimal? SponsorWagerAmount { get; set; }
    /// <summary>
    /// The sponsor's wager requirement
    /// </summary>
    public decimal? SponsorWagerRequirement { get; set; }
    /// <summary>
    /// Additive modifier that alters the house edge for your gambler entity
    /// </summary>
    public decimal HouseEdgeModifier { get; set; } = 0m;
    /// <summary>
    /// Total count of crack smoked
    /// </summary>
    public int CrackCounter { get; set; }
    /// <summary>
    /// Number of crack doses taken during the current high
    /// </summary>
    public int CrackHighDoses { get; set; }
    /// <summary>
    /// Saved crack tolerance prior to daily decay
    /// </summary>
    public int SavedTolerance { get; set; }
    /// <summary>
    /// How many floor nugs you got embedded in the carpet
    /// </summary>
    public int FloorNugs { get; set; }
    /// <summary>
    /// Time when your weed buff ends
    /// </summary>
    public DateTimeOffset? WeedBuffEnds { get; set; }
    /// <summary>
    /// Time when your crack buff ends
    /// </summary>
    public DateTimeOffset? CrackBuffEnds { get; set; }
    /// <summary>
    /// Last time crack was smoked
    /// </summary>
    public DateTimeOffset? LastSmokedCrack { get; set; }
    /// <summary>
    /// Last time the daily sponsorship bonus was claimed
    /// </summary>
    public DateTimeOffset? LastSponsorBonus { get; set; }
    /// <summary>
    /// Cumulative sponsorship XP
    /// </summary>
    public decimal SponsorXp { get; set; }
    /// <summary>
    /// Sponsorship XP lost to bad press since last apology tour
    /// </summary>
    public decimal SponsorXpLost { get; set; }
    /// <summary>
    /// Last time a bad press XP penalty was applied
    /// </summary>
    public DateTimeOffset? LastBadPress { get; set; }
    /// <summary>
    /// Time until which this profile accepts incoming loans
    /// </summary>
    public DateTimeOffset? LoanableUntil { get; set; }
    /// <summary>
    /// Time when rehab finishes
    /// </summary>
    public DateTimeOffset? RehabUntil { get; set; }
    /// <summary>
    /// Time when the current rehab stay started
    /// </summary>
    public DateTimeOffset? RehabStarted { get; set; }
    /// <summary>
    /// Asset ID of the currently equipped skin, if any
    /// </summary>
    public int? EquippedSkinAssetId { get; set; }
    /// <summary>
    /// Last time the equipped skin was swapped
    /// </summary>
    public DateTimeOffset? LastSkinSwap { get; set; }
    /// <summary>
    /// Time when the current psychosis episode began
    /// </summary>
    public DateTimeOffset? PsychosisSince { get; set; }
    /// <summary>
    /// Whether psychosis is currently on a high streak
    /// </summary>
    public bool PsychosisHigh { get; set; }
    /// <summary>
    /// Remaining wagers before psychosis may flip
    /// </summary>
    public int PsychosisStreakLeft { get; set; }
    /// <summary>
    /// Number of high/low flips during the current psychosis episode
    /// </summary>
    public int PsychosisFlips { get; set; }
    /// <summary>
    /// Rolling estimate of the user's usual bet size during psychosis
    /// </summary>
    public decimal PsychosisUsualBet { get; set; }
    /// <summary>
    /// Current psychosis bet-size patience multiplier
    /// </summary>
    public decimal PsychosisPatience { get; set; }
    /// <summary>
    /// Number of tiny bets placed during the current low streak
    /// </summary>
    public int PsychosisTinyBets { get; set; }
    /// <summary>
    /// Whether psychosis has baited the user with a high modifier on tiny bets
    /// </summary>
    public bool PsychosisBaited { get; set; }
    /// <summary>
    /// Last time a public psychosis announcement was sent for this profile
    /// </summary>
    public DateTimeOffset? LastPsychosisAnnounced { get; set; }
    /// <summary>
    /// When the current daily shoe market was generated
    /// </summary>
    public DateTimeOffset? ShoeMarketOpened { get; set; }
    /// <summary>
    /// Current daily shoe market offers
    /// </summary>
    public List<ShoeOfferModel> ShoeMarketOffers { get; set; } = new();
    /// <summary>
    /// Dodgy stat tracking
    /// </summary>
    public KasinoShopStatTrackerModel StatTracker { get; set; } = new();
}

public class KasinoShopStatTrackerModel
{
    public decimal TotalDeposited { get; set; }
    public decimal TotalWithdrawn { get; set; }
    public decimal TotalLossback { get; set; }
    /// <summary>
    /// Track wager statistics by game (list form for EF Core SQLite ToJson compatibility)
    /// </summary>
    public List<KasinoShopGameWagerStatModel> GameStats { get; set; } = new();
}

public class KasinoShopGameWagerStatModel
{
    public WagerGame Game { get; set; }
    public decimal TotalWagered { get; set; }
    public decimal NetProfit { get; set; }
}

public class KasinoShopProfileLoanDbModel
{
    /// <summary>
    /// ID for the database row
    /// </summary>
    public int Id { get; set; }
    /// <summary>
    /// Foreign key to borrower profile
    /// </summary>
    public int BorrowerId { get; set; }
    /// <summary>
    /// Profile of the user who owns this loan
    /// </summary>
    public KasinoShopProfileDbModel Borrower { get; set; } = null!;
    /// <summary>
    /// Foreign key to lender profile
    /// </summary>
    public int LenderId { get; set; }
    /// <summary>
    /// Profile of the user to whom this loan is owed/payable to
    /// </summary>
    public KasinoShopProfileDbModel Lender { get; set; } = null!;
    /// <summary>
    /// Borrower's gambler ID at the time the loan was created
    /// </summary>
    public int? BorrowerGamblerId { get; set; }
    /// <summary>
    /// Lender's gambler ID at the time the loan was created
    /// </summary>
    public int? LenderGamblerId { get; set; }
    /// <summary>
    /// Principal amount loaned
    /// </summary>
    public decimal Amount { get; set; }
    /// <summary>
    /// Interest rate fraction applied to the principal (e.g. 0.5 = 50% interest)
    /// </summary>
    public decimal InterestRate { get; set; } = 0.5m;
    /// <summary>
    /// Original total payout amount owed when the loan was issued
    /// </summary>
    public decimal OriginalPayoutAmount { get; set; }
    /// <summary>
    /// Remaining amount to be paid out to the lender
    /// </summary>
    public decimal PayoutAmount { get; set; }
    /// <summary>
    /// Cumulative amount repaid so far
    /// </summary>
    public decimal RepaidAmount { get; set; }
    /// <summary>
    /// Date and time loan entry was created
    /// </summary>
    public DateTimeOffset Created { get; set; }
    /// <summary>
    /// Creation timestamp as Unix epoch seconds for SQLite range queries
    /// </summary>
    public long CreatedUnixEpochSeconds { get; set; }
    /// <summary>
    /// Optional due date for the loan
    /// </summary>
    public DateTimeOffset? DueAt { get; set; }
    /// <summary>
    /// Due date as Unix epoch seconds for SQLite range queries
    /// </summary>
    public long? DueAtUnixEpochSeconds { get; set; }
    /// <summary>
    /// Timestamp of the most recent repayment
    /// </summary>
    public DateTimeOffset? LastPaymentAt { get; set; }
    /// <summary>
    /// Timestamp when the loan was closed
    /// </summary>
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>
    /// State of this loan
    /// </summary>
    public LoanState State { get; set; } = LoanState.Active;
}

public class KasinoShopProfileAssetDbModel
{
    /// <summary>
    /// ID for the database row
    /// </summary>
    public int Id { get; set; }
    /// <summary>
    /// Foreign key to owning profile
    /// </summary>
    public int ProfileId { get; set; }
    /// <summary>
    /// Profile of the user who owns this asset
    /// </summary>
    public KasinoShopProfileDbModel Profile { get; set; } = null!;
    /// <summary>
    /// Value of the item at the time of acquisition in Krypto
    /// </summary>
    public decimal OriginalValue { get; set; }
    /// <summary>
    /// What the value of the item is right now
    /// </summary>
    public decimal CurrentValue { get; set; }
    /// <summary>
    /// Asset name
    /// </summary>
    public string Name { get; set; } = "";
    /// <summary>
    /// Asset type
    /// </summary>
    public AssetType AssetType { get; set; }
    /// <summary>
    /// Bit flags describing asset state
    /// </summary>
    public KasinoShopProfileAssetState State { get; set; } = KasinoShopProfileAssetState.None;
    /// <summary>
    /// Date and time the asset was acquired
    /// </summary>
    public DateTimeOffset Acquired { get; set; }
    /// <summary>
    /// Acquisition timestamp as Unix epoch seconds for SQLite range queries
    /// </summary>
    public long AcquiredUnixEpochSeconds { get; set; }
    /// <summary>
    /// Optional 1:1 investment details when AssetType is Investment
    /// </summary>
    public KasinoShopProfileAssetInvestmentDbModel? Investment { get; set; }
    /// <summary>
    /// History of value changes (e.g. interest events)
    /// </summary>
    public List<KasinoShopProfileAssetValueChangeDbModel> ValueChangeReports { get; set; } = new();
    /// <summary>
    /// Use this to store enum values for assets that have a subtype (e.g. Car Type, SmashableType)
    /// </summary>
    public int? AssetSubType { get; set; }
    /// <summary>
    /// Serialized JSON for extra information where the schema can't accommodate for you
    /// </summary>
    public string? Extra { get; set; }
}

public class KasinoShopProfileAssetInvestmentDbModel
{
    /// <summary>
    /// ID for the database row
    /// </summary>
    public int Id { get; set; }
    /// <summary>
    /// Foreign key to related asset
    /// </summary>
    public int AssetId { get; set; }
    /// <summary>
    /// Related asset for this investment
    /// </summary>
    public KasinoShopProfileAssetDbModel Asset { get; set; } = null!;
    /// <summary>
    /// What type of investment it is
    /// </summary>
    public InvestmentType InvestmentType { get; set; }
    /// <summary>
    /// Last time interest was calculated
    /// </summary>
    public DateTimeOffset LastInterestCalculation { get; set; }
    /// <summary>
    /// Low point for interest calculations
    /// </summary>
    public decimal InterestRangeMin { get; set; }
    /// <summary>
    /// High point for interest calculations
    /// </summary>
    public decimal InterestRangeMax { get; set; }
    /// <summary>
    /// Last time property tax was calculated (for houses)
    /// </summary>
    public DateTimeOffset? LastTaxDayCalculated { get; set; }
    /// <summary>
    /// Unpaid property taxes owed (for houses)
    /// </summary>
    public decimal TaxesOwed { get; set; }
    /// <summary>
    /// Whether this investment is currently flagged for foreclosure
    /// </summary>
    public bool InForeclosure { get; set; }
    /// <summary>
    /// Use this to store enum values for investments that have a subtype (e.g. Shoe Brand)
    /// </summary>
    public int? InvestmentSubType { get; set; }
    /// <summary>
    /// Serialized JSON for extra information where the schema can't accommodate for you
    /// </summary>
    public string? Extra { get; set; }
}

public class KasinoShopProfileAssetValueChangeDbModel
{
    /// <summary>
    /// ID for the database row
    /// </summary>
    public int Id { get; set; }
    /// <summary>
    /// Foreign key to related asset
    /// </summary>
    public int AssetId { get; set; }
    /// <summary>
    /// Related asset
    /// </summary>
    public KasinoShopProfileAssetDbModel Asset { get; set; } = null!;
    /// <summary>
    /// Effect of the change
    /// </summary>
    public decimal ValueChangeEffect { get; set; }
    /// <summary>
    /// Change percent as percentage points (matching legacy display, e.g. 1.5 = 1.5%)
    /// </summary>
    public decimal ValueChangePercent { get; set; }
    /// <summary>
    /// Timestamp when the value change occurred
    /// </summary>
    public DateTimeOffset Time { get; set; }
    /// <summary>
    /// Timestamp as Unix epoch seconds for SQLite range queries
    /// </summary>
    public long TimeUnixEpochSeconds { get; set; }
    /// <summary>
    /// Descriptive text for the value change (like the source of it)
    /// </summary>
    public string Description { get; set; } = "";
}

[Flags]
public enum KasinoShopProfileStateFlags : ulong
{
    None = 0,
    IsSponsored = 1UL << 0,
    IsWeeded = 1UL << 1,
    IsCracked = 1UL << 2,
    IsInWithdrawal = 1UL << 3,
    IsLoanable = 1UL << 4,
    InRehab = 1UL << 5,
    HasSoberChip = 1UL << 6,
    IsPsychotic = 1UL << 7,
    PsychosisHigh = 1UL << 8,
    PsychosisBaited = 1UL << 9
}

[Flags]
public enum KasinoShopProfileAssetState : ulong
{
    None = 0,
    /// <summary>
    /// Applicable to smashable objects (e.g. PC peripherals)
    /// </summary>
    IsSmashed = 1UL << 0,
    /// <summary>
    /// Applicable to cars currently out on a work shift
    /// </summary>
    IsAtWork = 1UL << 1,
    /// <summary>
    /// Applicable to houses flagged for foreclosure due to unpaid taxes
    /// </summary>
    IsInForeclosure = 1UL << 2,
    /// <summary>
    /// Applicable to currently equipped skins
    /// </summary>
    IsEquipped = 1UL << 3
}

public enum AssetType
{
    Investment,
    Smashable,
    Car,
    Random
}

public enum InvestmentType
{
    Shoes,
    Stake,
    Gold,
    Silver,
    Skin,
    House,
    Random
}

public enum LoanState
{
    /// <summary>
    /// Loan not fully paid but borrower still in good standing
    /// </summary>
    Active,
    /// <summary>
    /// Past due but not yet a serious violation of terms
    /// </summary>
    Delinquent,
    /// <summary>
    /// Loan terms violated, time to collect
    /// </summary>
    Default,
    /// <summary>
    /// Loan settled by agreement to amended terms (e.g. paid off less than the full amount)
    /// </summary>
    Settled,
    /// <summary>
    /// Loan fully repaid for the total amount and closed out
    /// </summary>
    Repaid,
    /// <summary>
    /// Written off debt due to being unable to collect
    /// </summary>
    Uncollectible,
    /// <summary>
    /// Administrative state for loans canceled due to serious malfeasance
    /// </summary>
    Canceled
}
