using System.Text.Json.Serialization;

namespace KfChatDotNetBot.Models;

/// <summary>
/// Holds global runtime state and persisted timer deadlines for the kasino shop (stored in Redis)
/// </summary>
public class KasinoShopStateModel
{
    public decimal DefaultHouseEdgeModifier { get; set; } = 0m;
    public DateTimeOffset? LeverReturnsAt { get; set; }
    public DateTimeOffset? NextTaxCollectionAt { get; set; }
    public DateTimeOffset? NextPsychosisPollAt { get; set; }
}

/// <summary>
/// JSON setting entry for psychosis whisper pools.
/// OnWin: true = after win only, false = after loss only, null = anytime.
/// </summary>
public class WhisperSettingEntry
{
    public string Text { get; set; } = "";
    public bool? OnWin { get; set; }
}

/// <summary>
/// JSON setting entry for case opening odds.
/// </summary>
public class CaseOddSettingEntry
{
    public double Chance { get; set; }
    public decimal Worth { get; set; }
}

/// <summary>
/// JSON setting entry for skin tag buffs.
/// </summary>
public class SkinBuffSettingEntry
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SkinBuff Buff { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// JSON setting entry for sponsorship progression levels.
/// </summary>
public class SponsorLevelSettingEntry
{
    public decimal Xp { get; set; }
    public decimal Bonus { get; set; }
}

/// <summary>
/// JSON setting entry for inclusive min/max decimal ranges (e.g. daily interest rates).
/// </summary>
public class DecimalRangeSetting
{
    public decimal Min { get; set; }
    public decimal Max { get; set; }
}

/// <summary>
/// JSON setting entry for shoe brand random price ranges.
/// </summary>
public class ShoePriceRangeSetting
{
    public decimal Min { get; set; }
    public decimal Max { get; set; }
}

/// <summary>
/// Individual shoe listing inside a profile's daily shoe market (stored inside EF ToJson()).
/// </summary>
public class ShoeOfferModel
{
    public ShoeBrand Brand { get; set; }
    public decimal Price { get; set; }
}

/// <summary>
/// Convenience DTO representing a profile's daily shoe market snapshot.
/// </summary>
public class ShoeMarketModel
{
    public DateTimeOffset? Opened { get; set; }
    public List<ShoeOfferModel> Offers { get; set; } = new();
}

/// <summary>
/// JSON payload stored in KasinoShopProfileAssetDbModel.Extra for Car assets.
/// </summary>
public class CarExtraData
{
    public Cars CarType { get; set; }
    public decimal JobValue { get; set; }
    public DateTimeOffset? LastWorked { get; set; }
    public DateTimeOffset? ShiftEndsAt { get; set; }
    public bool IsAtWork { get; set; }
}

/// <summary>
/// JSON payload stored in KasinoShopProfileAssetDbModel.Extra (or Investment.Extra) for Skin assets.
/// </summary>
public class SkinExtraData
{
    public string ObjectName { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Color { get; set; } = "";
    public string Emoji { get; set; } = "";
}

/// <summary>
/// JSON payload stored in KasinoShopProfileAssetDbModel.Extra (or Investment.Extra) for Shoe assets.
/// </summary>
public class ShoeExtraData
{
    public ShoeBrand Brand { get; set; }
}

/// <summary>
/// JSON payload stored in KasinoShopProfileAssetDbModel.Extra for Smashable assets.
/// </summary>
public class SmashableExtraData
{
    public SmashableType SmashableType { get; set; }
}

public enum SmashableType
{
    Headphones,
    Keyboard,
    Mouse
}

public enum SkinBuff
{
    WinRate,
    Rigged,
    SaleFee,
    CrackPrice,
    WeedLength,
    WorkPay,
    SponsorXp,
    BadPress,
    RehabPrice,
    HighStreak,
    Calm,
    RelapsePrice
}

public enum ShoeBrand
{
    Yeezy,
    Adidas,
    Jordan
}

public enum Cars
{
    Civic,
    Bentley,
    Audi,
    Bmw
}

/// <summary>
/// All the different types of rigging (not all implemented yet).
/// switch - flip the switch to make RTP really bad, flip it again to make it really good
/// button - resets to 0
/// lever - does nothing for now, psychological effect maybe
/// panel - not implemented, theoretical future html link for a rigging panel with codes similar to cecil helper
/// keypad - sets the current RTP modifier; values over 1000 represent negative values (e.g. 1000.5 = -0.5)
/// dial - dial up or down increases or decreases rtp by step
/// electromagnet - not implemented, theoretical future tool to rig roulette games during the betting phase
/// </summary>
public enum Rigging
{
    Switch,
    Button,
    Lever,
    Panel,
    Keypad,
    Dial,
    Electromagnet
}
