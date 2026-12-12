using EphyraChatClient.Models.Wire;

namespace EphyraChatClient.Models.Events;

// All events are raised one at a time, in order, on a thread of their own. Blocking inside a handler holds up the events
// behind it but never the socket, so it's safe to wait on things like EditMessageAsync from in here.
public class EventHandlers
{
    /// <summary>Socket is up and the host has told us who we are. Rooms get (re)joined automatically after this</summary>
    public delegate void OnConnectedEventHandler(object sender, ChatWelcomeModel welcome);

    public delegate void OnDisconnectedEventHandler(object sender, ChatDisconnectedModel disconnection);

    /// <summary>A new session cookie was issued. Good time to persist GetCookies()</summary>
    public delegate void OnSessionEstablishedEventHandler(object sender);

    public delegate void OnAdmissionFailedEventHandler(object sender, ChatAdmissionFailedModel failure);

    public delegate void OnLinkStateChangedEventHandler(object sender, string linkState);

    public delegate void OnRoomJoinedEventHandler(object sender, ChatRoomJoinedModel room);

    public delegate void OnRoomJoinFailedEventHandler(object sender, ChatRoomJoinFailedModel failure);

    public delegate void OnRoomLeftEventHandler(object sender, string roomUuid, string? reason);

    /// <summary>The complete list of who's in the room. The host sends the lot every time it changes</summary>
    public delegate void OnPresenceEventHandler(object sender, string roomUuid, List<ChatPrincipalModel> principals);

    // The host doesn't have join/part events, these come from comparing each presence list with the one before it.
    // On first join (and after every reconnect) you'll get the entire user list here, which may be massive
    public delegate void OnUsersJoinedEventHandler(object sender, string roomUuid, List<ChatPrincipalModel> principals);

    public delegate void OnUsersPartedEventHandler(object sender, string roomUuid, List<ChatPrincipalModel> principals);

    public delegate void OnMessageEventHandler(object sender, ChatMessageModel message);

    public delegate void OnMessageDeletedEventHandler(object sender, ChatMessageDeletedModel deletion);

    public delegate void OnReactionEventHandler(object sender, ChatReactionModel reaction);

    public delegate void OnSubtitleChangedEventHandler(object sender, string roomUuid, string? subtitle);

    /// <summary>
    /// A message was pinned as the room's message of the day, or the pin was taken down (motd is null). Pins from the
    /// backlog come through here too, in the order they happened, so check the origin before announcing anything.
    /// GetMotd() always has the current one
    /// </summary>
    public delegate void OnMotdChangedEventHandler(object sender, string roomUuid, ChatMotdModel? motd, ChatEntryOrigin origin);

    /// <summary>
    /// A stream was featured at the top of the room, or taken down (stream is null). GetStream() always has the
    /// current one. As it shares its spot with the message of the day, featuring a stream also raises OnMotdChanged
    /// with null if there was a pinned message, and the other way around
    /// </summary>
    public delegate void OnStreamChangedEventHandler(object sender, string roomUuid, ChatStreamModel? stream, ChatEntryOrigin origin);

    /// <summary>Somebody was sanctioned (muted) or had a sanction lifted</summary>
    public delegate void OnSanctionEventHandler(object sender, ChatSanctionModel sanction);

    /// <summary>
    /// Something happened to one of our side rooms: it was opened, closed, somebody posted in it, its members changed.
    /// Comes in whether the room is subscribed or not
    /// </summary>
    public delegate void OnSideRoomChangedEventHandler(object sender, ChatSideRoomChangedModel change);

    /// <summary>A member was added to, left or was removed from a side room we're subscribed to, or it got a new name or owner</summary>
    public delegate void OnSideRoomEventEventHandler(object sender, ChatSideRoomEventModel sideRoomEvent);

    /// <summary>
    /// Somebody's display name, avatar or badges changed. Previous is what was known about them before, null if this
    /// client had never come across them
    /// </summary>
    public delegate void OnPrincipalChangedEventHandler(object sender, ChatPrincipalModel principal, ChatPrincipalModel? previous);

    /// <summary>Every log entry regardless of kind, including the ones which also have an event of their own</summary>
    public delegate void OnEntryEventHandler(object sender, EntryFrame entry, ChatEntryOrigin origin);

    /// <summary>
    /// The host refused something that wasn't an edit/delete (those report through their return value) or a join
    /// </summary>
    public delegate void OnErrorEventHandler(object sender, ChatErrorModel error);

    /// <summary>A frame type this client doesn't know about. Raw JSON so you can do something with it</summary>
    public delegate void OnUnknownFrameEventHandler(object sender, string frameType, string json);
}
