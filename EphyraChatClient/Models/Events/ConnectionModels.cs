namespace EphyraChatClient.Models.Events;

public class ChatWelcomeModel
{
    /// <summary>Who the chat host thinks we are</summary>
    public string? PrincipalUuid { get; set; }
    public string? DisplayName { get; set; }
    public required string LinkState { get; set; }
    public string? EmoticonRevision { get; set; }
    public bool? UploadsAvailable { get; set; }
    public List<string> SideRoomUuids { get; set; } = [];
}

public class ChatDisconnectedModel
{
    /// <summary>False if the socket never even opened (refused upgrade, network failure)</summary>
    public bool WasConnected { get; set; }
    /// <summary>True if we'd made it as far as the welcome frame</summary>
    public bool WasWelcomed { get; set; }
    /// <summary>
    /// WebSocket close code if there was one. Ephyra specific ones are 4001/4003 (session refused), 4004 (banned),
    /// 4008 (we closed it as the host stopped answering pings), 4009 (stale) and 4010 (not permitted)
    /// </summary>
    public int? CloseCode { get; set; }
    public string? CloseDescription { get; set; }
    /// <summary>HTTP status of the upgrade if it was refused. 401 means the session cookie is missing or dead</summary>
    public int? UpgradeStatusCode { get; set; }
    public Exception? Exception { get; set; }
    /// <summary>
    /// False means the client has given up (banned, not permitted, or you stopped it) and nothing more will happen
    /// until you call ReconnectAsync or StartAsync
    /// </summary>
    public bool WillReconnect { get; set; }
    /// <summary>Why the client gave up if <see cref="WillReconnect"/> is false</summary>
    public string? HaltReason { get; set; }
}

public enum ChatAdmissionFailure
{
    /// <summary>The forum itself said no (401/403). Usually means the forum cookies are dead</summary>
    ForumRefused,
    /// <summary>The forum (or whatever is in front of it) didn't give us a ticket</summary>
    ForumUnreachable,
    /// <summary>Got a ticket, but the chat host wouldn't swap it for a session</summary>
    ChatHostRefused,
    /// <summary>The ticket provider you supplied threw</summary>
    TicketProviderFailed,
    /// <summary>
    /// A challenge (a 203, or a 401 saying challenge_required) is standing in the way and it couldn't be solved, or
    /// there's no challenge solver configured
    /// </summary>
    ChallengeFailed
}

public class ChatAdmissionFailedModel
{
    public required ChatAdmissionFailure Failure { get; set; }
    public int? StatusCode { get; set; }
    public Exception? Exception { get; set; }
}

public class ChatRoomJoinedModel
{
    public required string RoomUuid { get; set; }
    /// <summary>listed or side</summary>
    public string? RoomKind { get; set; }
    /// <summary>Sequence of the newest entry in the room at the time of joining</summary>
    public long? HeadSeq { get; set; }
    /// <summary>
    /// True if we told the host where we were up to, meaning what follows is only what was missed. False means
    /// what follows is the regular backlog
    /// </summary>
    public bool Resumed { get; set; }
    /// <summary>The room's message of the day at the time of joining, null if nothing is pinned</summary>
    public ChatMotdModel? Motd { get; set; }
    /// <summary>The stream featured in the room at the time of joining, null if there isn't one</summary>
    public ChatStreamModel? Stream { get; set; }
    /// <summary>Who's in the room and what sort it is, if it's a side room. Null for listed rooms</summary>
    public ChatSideRoomModel? SideRoom { get; set; }
}

/// <summary>
/// A room's message of the day. In Ephyra that's one of the room's own messages pinned to the top of it
/// </summary>
public class ChatMotdModel
{
    public required string RoomUuid { get; set; }
    /// <summary>The message that's pinned</summary>
    public required string MessageUuid { get; set; }
    /// <summary>The pinned message as rendered by the host</summary>
    public string Html { get; set; } = string.Empty;
    /// <summary>A cut down rendering meant for showing on one line. Files are plain links in this one</summary>
    public string PreviewHtml { get; set; } = string.Empty;
    /// <summary>Who wrote the pinned message (not who pinned it). Null if the host didn't say</summary>
    public ChatPrincipalModel? Author { get; set; }
}

public class ChatRoomJoinFailedModel
{
    public required string RoomUuid { get; set; }
    public string? Code { get; set; }
    /// <summary>True if the host denied us outright, false if the client is going to try again shortly</summary>
    public bool Terminal { get; set; }
}

public class ChatErrorModel
{
    public string? Code { get; set; }
    /// <summary>
    /// What the refused frame was about. For a message you tried to post it's the client nonce, for a reaction it's the
    /// message UUID
    /// </summary>
    public string? Ref { get; set; }
    public bool IsTransient { get; set; }
}

public enum ChatCommandStatus
{
    Applied,
    /// <summary>The host turned it down, see Code</summary>
    Refused,
    /// <summary>The message changed underneath us and a retry with fresh state didn't help either</summary>
    Conflict,
    /// <summary>Never heard back. It may or may not have been applied</summary>
    TimedOut,
    /// <summary>Couldn't be sent as the chat isn't connected (or the link is frozen)</summary>
    NotConnected,
    /// <summary>Don't know the message's current state and the host wouldn't tell us</summary>
    UnknownMessage,
    /// <summary>
    /// The host was rate limiting us and still was when the command timeout ran out. It was not applied, and the
    /// client is holding back everything else it sends too, so give it a while before trying again
    /// </summary>
    RateLimited,
    /// <summary>
    /// An edit that was never sent as a newer edit (or a delete) of the same message was already waiting behind it
    /// </summary>
    Superseded
}

public class ChatCommandResultModel
{
    public required ChatCommandStatus Status { get; set; }
    public string? Code { get; set; }
    public string? MessageUuid { get; set; }
    /// <summary>
    /// The UUID the operation was sent under. For a sanction this is also the UUID of the sanction itself, which is
    /// what lifting it again takes
    /// </summary>
    public string? OperationUuid { get; set; }
    public long? RoomSeq { get; set; }
    public long? MessageStateSeq { get; set; }
    public bool Success => Status == ChatCommandStatus.Applied;
}

public class ChatRoomHeadModel
{
    public required string RoomUuid { get; set; }
    public long? HeadSeq { get; set; }
    /// <summary>The whole JSON object for the room as the host sent it, in case there's a name or something in there</summary>
    public string? RawJson { get; set; }
}

public class ChatWhoisModel
{
    public required string PrincipalUuid { get; set; }
    /// <summary>Forum user ID</summary>
    public required int UserId { get; set; }
    public string? Username { get; set; }
}
