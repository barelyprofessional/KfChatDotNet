namespace KfChatDotNetBot.Models;

/// <summary>
/// What sort of room a message came from
/// </summary>
public enum RoomType
{
    /// <summary>A listed room anybody can walk into. In practice the bot's main room, it doesn't listen to the others</summary>
    Public,
    /// <summary>A private room that can hold any number of people</summary>
    Group,
    /// <summary>A private chat between the bot and one other person. What whispers turned into</summary>
    Direct
}

/// <summary>
/// The sorts of room a command can be invoked from. Combine them, e.g. Public | Group. A command that says nothing
/// gets <see cref="All"/>
/// </summary>
[Flags]
public enum SupportedRoomTypes
{
    /// <summary>Anywhere, including whatever sorts of room turn up in future</summary>
    All = 0,
    Public = 1,
    Group = 2,
    Direct = 4
}

public static class RoomTypeExtensions
{
    /// <summary>
    /// Whether a command which supports these room types can be invoked from a room of the given type
    /// </summary>
    public static bool Supports(this SupportedRoomTypes supported, RoomType roomType)
    {
        if (supported == SupportedRoomTypes.All) return true;
        var flag = roomType switch
        {
            RoomType.Public => SupportedRoomTypes.Public,
            RoomType.Group => SupportedRoomTypes.Group,
            RoomType.Direct => SupportedRoomTypes.Direct,
            _ => SupportedRoomTypes.All
        };
        // A sort of room this doesn't know about is only for commands that take everything
        return flag != SupportedRoomTypes.All && supported.HasFlag(flag);
    }
}
