namespace EphyraChatClient.Models.Events;

public enum ChatSideRoomKind
{
    /// <summary>A chat between two people ("pair" on the wire). The closest thing Ephyra has to whispers</summary>
    Direct,
    /// <summary>Any number of people. Has an owner and may have a name</summary>
    Group
}

public class ChatSideRoomMemberModel
{
    public required string PrincipalUuid { get; set; }
    public required string DisplayName { get; set; }
    public Uri? AvatarUrl { get; set; }
    public DateTimeOffset? AddedAt { get; set; }
}

/// <summary>
/// A side room: a private room that only its members can see. Unlike a listed room you're a member of it whether
/// you're connected or not, and being subscribed to it (so its messages arrive) is a separate thing from being in it
/// </summary>
public class ChatSideRoomModel
{
    public required string RoomUuid { get; set; }
    public ChatSideRoomKind Kind { get; set; }
    /// <summary>Groups only, null unless somebody named it</summary>
    public string? Title { get; set; }
    /// <summary>The room's slug, null unless it has one</summary>
    public string? Slug { get; set; }
    /// <summary>Groups only</summary>
    public string? OwnerPrincipalUuid { get; set; }
    /// <summary>Everyone in it, ourselves included</summary>
    public List<ChatSideRoomMemberModel> Members { get; set; } = [];
    /// <summary>Sequence of the newest message in it, as far as we've been told</summary>
    public long? LastMessageSeq { get; set; }
    /// <summary>How far we've read it according to the host, see <see cref="EphyraClient.MarkReadAsync"/></summary>
    public long? ReadSeq { get; set; }
    public bool Unread => LastMessageSeq != null && LastMessageSeq > (ReadSeq ?? 0);
    /// <summary>Only set on rooms from the REST listing: the whole JSON object as the host sent it</summary>
    public string? RawJson { get; set; }
}

public enum ChatSideRoomChange
{
    /// <summary>Something this client doesn't know about, see RawChange</summary>
    Unknown,
    /// <summary>We're in a side room we weren't in before: somebody opened a direct chat with us or added us to a group</summary>
    Opened,
    /// <summary>We're no longer in it</summary>
    Closed,
    /// <summary>Somebody (possibly us) posted in it</summary>
    Message,
    Members,
    Title,
    Owner,
    Read
}

/// <summary>
/// The host telling us something happened to one of our side rooms. These arrive whether or not the room is subscribed
/// </summary>
public class ChatSideRoomChangedModel
{
    public required string RoomUuid { get; set; }
    public ChatSideRoomChange Change { get; set; }
    public string? RawChange { get; set; }
    /// <summary>For <see cref="ChatSideRoomChange.Message"/> this is the sequence of the message that was just posted</summary>
    public long? LastMessageSeq { get; set; }
    public long? ReadSeq { get; set; }
}

public enum ChatSideRoomEventKind
{
    MemberAdded,
    /// <summary>They left of their own accord</summary>
    MemberLeft,
    /// <summary>The owner threw them out</summary>
    MemberRemoved,
    TitleSet,
    OwnerSet
}

/// <summary>
/// Something in a side room's log that changes the room itself rather than what's said in it
/// </summary>
public class ChatSideRoomEventModel
{
    public required string RoomUuid { get; set; }
    public long RoomSeq { get; set; }
    public ChatSideRoomEventKind Kind { get; set; }
    /// <summary>Who was added, left, got removed or became the owner. Null for a title change</summary>
    public string? PrincipalUuid { get; set; }
    /// <summary>Only for <see cref="ChatSideRoomEventKind.MemberAdded"/></summary>
    public ChatSideRoomMemberModel? Member { get; set; }
    /// <summary>Only for <see cref="ChatSideRoomEventKind.TitleSet"/>. Null means the name was taken off</summary>
    public string? Title { get; set; }
    public string? ActorPrincipalUuid { get; set; }
    public DateTimeOffset? At { get; set; }
    /// <summary>True if it's us who left or got removed, in which case the host is about to drop us from the room</summary>
    public bool IsSelf { get; set; }
    public ChatEntryOrigin Origin { get; set; }
    /// <summary>The room as it stands after this. Entries out of a replay don't change it, the join already accounted for them</summary>
    public ChatSideRoomModel? Room { get; set; }
}

public enum ChatSideRoomOpenStatus
{
    Opened,
    /// <summary>The host said no, see Code (side_room_refused, too_many_rooms, muted, not_permitted, ...)</summary>
    Refused,
    /// <summary>Never heard back</summary>
    TimedOut,
    /// <summary>Couldn't be sent as the chat isn't connected (or the link is frozen)</summary>
    NotConnected,
    /// <summary>The host is rate limiting us and it wasn't going to get sent in time</summary>
    RateLimited
}

public class ChatSideRoomOpenResultModel
{
    public required ChatSideRoomOpenStatus Status { get; set; }
    public string? Code { get; set; }
    /// <summary>The room, which this connection is now subscribed to. Null unless it worked</summary>
    public ChatSideRoomModel? Room { get; set; }
    public bool Success => Status == ChatSideRoomOpenStatus.Opened && Room != null;
}

public class ChatSideRoomPageModel
{
    /// <summary>Most recently active first</summary>
    public List<ChatSideRoomModel> Rooms { get; set; } = [];
    /// <summary>Pass to the next call to get the page after this one. Null when this was the last</summary>
    public string? NextCursor { get; set; }
}
