using System.Text.Json;
using System.Text.Json.Serialization;

namespace EphyraChatClient.Models.Wire;

// Everything in here is a 1:1 mapping of what the chat host sends over the socket. The "t" property decides which of
// these a frame gets deserialized into. Unknown properties are ignored so the host can grow without breaking us.

// {"t":"welcome","principal_uuid":"019e618a-...","display_name":"Flaming Dumpster","link_state":"linked",
//  "emoticon_revision":"4972343c1ae09a68","uploads_available":false,"side_rooms":[]}
public class WelcomeFrame
{
    [JsonPropertyName("principal_uuid")]
    public string? PrincipalUuid { get; set; }
    [JsonPropertyName("display_name")]
    public string? DisplayName { get; set; }
    [JsonPropertyName("link_state")]
    public string? LinkState { get; set; }
    [JsonPropertyName("emoticon_revision")]
    public string? EmoticonRevision { get; set; }
    [JsonPropertyName("uploads_available")]
    public bool? UploadsAvailable { get; set; }
    [JsonPropertyName("side_rooms")]
    public List<SideRoomFrame>? SideRooms { get; set; }
}

public class SideRoomFrame
{
    [JsonPropertyName("chat_room_uuid")]
    public string? ChatRoomUuid { get; set; }
    [JsonPropertyName("head_seq")]
    public long? HeadSeq { get; set; }
}

// {"t":"joined","chat_room_uuid":"01a1f0f8-...","chat_room_kind":"listed","head_seq":1594}
public class JoinedFrame
{
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("chat_room_kind")]
    public string? ChatRoomKind { get; set; }
    [JsonPropertyName("head_seq")]
    public long? HeadSeq { get; set; }
    // Only sent for side rooms
    [JsonPropertyName("members")]
    public List<PrincipalFrame>? Members { get; set; }
    // Side rooms only: pair (a direct chat between two people) or group
    [JsonPropertyName("side_room_kind")]
    public string? SideRoomKind { get; set; }
    // Groups only, and only if somebody gave it a name
    [JsonPropertyName("title")]
    public string? Title { get; set; }
    // Side rooms only, null unless it has one
    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
    // Groups only
    [JsonPropertyName("owner_principal_uuid")]
    public string? OwnerPrincipalUuid { get; set; }
    // Side rooms only: how far we've read it according to the host
    [JsonPropertyName("read_seq")]
    public long? ReadSeq { get; set; }
    // The room's pinned message, if it has one. Side rooms never do
    [JsonPropertyName("chat_room_motd")]
    public RoomMotdFrame? ChatRoomMotd { get; set; }
    // The stream featured at the top of the room, left out when there isn't one. It shares the one pin slot with the
    // message of the day, so a room that has this has no pinned message showing
    [JsonPropertyName("chat_room_stream")]
    public RoomStreamFrame? ChatRoomStream { get; set; }
}

// A featured stream. A chat_room_stream_set entry carries these same properties directly on the entry, all of them
// null when the stream was taken down
public class RoomStreamFrame
{
    /// <summary>youtube, twitch, kick or rumble</summary>
    [JsonPropertyName("chat_room_stream_provider")]
    public string? ChatRoomStreamProvider { get; set; }
    /// <summary>What the provider knows it as: a video ID for YouTube, a channel for Twitch and Kick, an embed ID for Rumble</summary>
    [JsonPropertyName("chat_room_stream_source")]
    public string? ChatRoomStreamSource { get; set; }
    [JsonPropertyName("chat_room_stream_url")]
    public string? ChatRoomStreamUrl { get; set; }
}

// {"t":"side_room_changed","chat_room_uuid":"...","change":"message","last_message_seq":12,"read_seq":9}
// Not tied to a subscription: every connection hears these for each of its principal's side rooms, joined or not, and
// for its own posts too. It's how you find out somebody has opened a direct chat with you or said something in one
public class SideRoomChangedFrame
{
    [JsonPropertyName("chat_room_uuid")]
    public string? ChatRoomUuid { get; set; }
    /// <summary>opened, closed, message, members, title, owner or read</summary>
    [JsonPropertyName("change")]
    public string? Change { get; set; }
    /// <summary>On a message change this is the sequence of the message that was just posted</summary>
    [JsonPropertyName("last_message_seq")]
    public long? LastMessageSeq { get; set; }
    [JsonPropertyName("read_seq")]
    public long? ReadSeq { get; set; }
}

// The message of the day, which is one of the room's messages pinned to the top of it. A chat_room_motd_set entry
// carries these same properties directly on the entry. No chat_message_uuid means there's no pin
public class RoomMotdFrame
{
    [JsonPropertyName("chat_message_uuid")]
    public string? ChatMessageUuid { get; set; }
    [JsonPropertyName("chat_room_motd_html")]
    public string? ChatRoomMotdHtml { get; set; }
    // Cut down version for showing on one line, files are just links in this one
    [JsonPropertyName("chat_room_motd_preview_html")]
    public string? ChatRoomMotdPreviewHtml { get; set; }
    [JsonPropertyName("author_principal_uuid")]
    public string? AuthorPrincipalUuid { get; set; }
    [JsonPropertyName("author_display_name")]
    public string? AuthorDisplayName { get; set; }
    [JsonPropertyName("author_avatar_url")]
    public string? AuthorAvatarUrl { get; set; }
}

// {"t":"left","chat_room_uuid":"...","reason":"..."}
public class LeftFrame
{
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

// Used for "resync" and "elided", which carry nothing else we care about
public class RoomFrame
{
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("room_seq")]
    public long? RoomSeq { get; set; }
}

// {"t":"presence","chat_room_uuid":"...","principals":[{"principal_uuid":"...","display_name":"Null",
//  "avatar_url":"https://kiwifarms.net/data/avatars/m/0/1.avif?1793536131","badges":["green","hidden","primary"]}]}
// Note this is always the whole list for the room, never a delta
// A single principal on its own also turns up as {"t":"principal_changed","principal_uuid":"...",...} when somebody's
// name, avatar or badges change. That one isn't tied to a room
public class PresenceFrame
{
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("principals")]
    public List<PrincipalFrame>? Principals { get; set; }
    // How many guests have the room's featured stream open. They're only ever counted, never listed
    [JsonPropertyName("watching_guests")]
    public JsonElement? WatchingGuests { get; set; }
}

public class PrincipalFrame
{
    [JsonPropertyName("principal_uuid")]
    public string? PrincipalUuid { get; set; }
    [JsonPropertyName("display_name")]
    public string? DisplayName { get; set; }
    [JsonPropertyName("avatar_url")]
    public string? AvatarUrl { get; set; }
    [JsonPropertyName("badges")]
    public List<string>? Badges { get; set; }
    // Presence lists only: true while they've got the room's featured stream open
    [JsonPropertyName("watching")]
    public JsonElement? Watching { get; set; }
    // Side room member lists only: when they were added
    [JsonPropertyName("added_at")]
    public JsonElement? AddedAt { get; set; }
}

public class MentionFrame
{
    [JsonPropertyName("principal_uuid")]
    public string? PrincipalUuid { get; set; }
    [JsonPropertyName("present")]
    public bool Present { get; set; }
}

/// <summary>
/// One entry of a room's log. What's populated depends on <see cref="Kind"/>, see <see cref="EntryKinds"/>
/// </summary>
public class EntryFrame
{
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("room_seq")]
    public long RoomSeq { get; set; }
    [JsonPropertyName("kind")]
    public string? Kind { get; set; }
    [JsonPropertyName("entry_uuid")]
    public string? EntryUuid { get; set; }
    /// <summary>Unix timestamp (seconds) of when this entry was written to the log</summary>
    [JsonPropertyName("at")]
    public long? At { get; set; }
    [JsonPropertyName("actor_principal_uuid")]
    public string? ActorPrincipalUuid { get; set; }
    [JsonPropertyName("imported")]
    public bool Imported { get; set; }
    [JsonPropertyName("chat_message_uuid")]
    public string? ChatMessageUuid { get; set; }
    [JsonPropertyName("revision")]
    public int? Revision { get; set; }
    [JsonPropertyName("body_bbcode")]
    public string? BodyBbcode { get; set; }
    [JsonPropertyName("mentions")]
    public List<MentionFrame>? Mentions { get; set; }
    [JsonPropertyName("author_principal_uuid")]
    public string? AuthorPrincipalUuid { get; set; }
    // Never seen this as anything but null on a posted entry so not assuming what type it is
    [JsonPropertyName("edited_at")]
    public JsonElement? EditedAt { get; set; }
    [JsonPropertyName("html")]
    public string? Html { get; set; }
    /// <summary>Only present on the live echo of a message this connection posted. Replays don't carry it</summary>
    [JsonPropertyName("client_nonce")]
    public string? ClientNonce { get; set; }
    // chat_message_reaction_set
    [JsonPropertyName("principal_uuid")]
    public string? PrincipalUuid { get; set; }
    [JsonPropertyName("reaction_code")]
    public string? ReactionCode { get; set; }
    // Moderation style entries (tombstone, revise, sanctions)
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
    [JsonPropertyName("notify_author")]
    public bool? NotifyAuthor { get; set; }
    [JsonPropertyName("message_state_seq")]
    public long? MessageStateSeq { get; set; }
    // chat_room_subtitle_set
    [JsonPropertyName("chat_room_subtitle")]
    public string? ChatRoomSubtitle { get; set; }
    // chat_room_motd_set, along with chat_message_uuid and author_principal_uuid above. No chat_message_uuid means
    // the pin was taken down
    [JsonPropertyName("chat_room_motd_html")]
    public string? ChatRoomMotdHtml { get; set; }
    [JsonPropertyName("chat_room_motd_preview_html")]
    public string? ChatRoomMotdPreviewHtml { get; set; }
    [JsonPropertyName("author_display_name")]
    public string? AuthorDisplayName { get; set; }
    [JsonPropertyName("author_avatar_url")]
    public string? AuthorAvatarUrl { get; set; }
    // chat_side_room_member_added names who with principal_uuid, display_name and avatar_url.
    // chat_side_room_member_left, chat_side_room_member_removed and chat_side_room_owner_set only have principal_uuid
    [JsonPropertyName("display_name")]
    public string? DisplayName { get; set; }
    [JsonPropertyName("avatar_url")]
    public string? AvatarUrl { get; set; }
    // chat_side_room_title_set. Null or empty means the name was taken off again
    [JsonPropertyName("title")]
    public string? Title { get; set; }
    // chat_room_stream_set. All three are null when the stream was taken down
    [JsonPropertyName("chat_room_stream_provider")]
    public string? ChatRoomStreamProvider { get; set; }
    [JsonPropertyName("chat_room_stream_source")]
    public string? ChatRoomStreamSource { get; set; }
    [JsonPropertyName("chat_room_stream_url")]
    public string? ChatRoomStreamUrl { get; set; }
    /// <summary>Anything else the host sent that isn't modelled above</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public static class EntryKinds
{
    public const string MessagePosted = "chat_message_posted";
    public const string MessageRevised = "chat_message_revised";
    public const string MessageRestored = "chat_message_restored";
    public const string MessageTombstoned = "chat_message_tombstoned";
    public const string MessagePurged = "chat_message_purged";
    public const string MessageReactionSet = "chat_message_reaction_set";
    public const string RoomSubtitleSet = "chat_room_subtitle_set";
    public const string RoomMotdSet = "chat_room_motd_set";
    public const string RoomStreamSet = "chat_room_stream_set";
    public const string SanctionApplied = "chat_sanction_applied";
    public const string SanctionLifted = "chat_sanction_lifted";
    public const string SideRoomMemberAdded = "chat_side_room_member_added";
    /// <summary>They walked out</summary>
    public const string SideRoomMemberLeft = "chat_side_room_member_left";
    /// <summary>The owner threw them out</summary>
    public const string SideRoomMemberRemoved = "chat_side_room_member_removed";
    public const string SideRoomTitleSet = "chat_side_room_title_set";
    public const string SideRoomOwnerSet = "chat_side_room_owner_set";
}

// {"t":"command_ack","chat_operation_uuid":"22f71d67-...","intent_digest":"ae91...","status":"applied",
//  "outcome":"applied","chat_room_uuid":"...","chat_message_uuid":"...","room_seq":1655,"message_state_seq":1655}
public class CommandAckFrame
{
    [JsonPropertyName("chat_operation_uuid")]
    public string? ChatOperationUuid { get; set; }
    [JsonPropertyName("intent_digest")]
    public string? IntentDigest { get; set; }
    /// <summary>pending, applied, refused or conflict</summary>
    [JsonPropertyName("status")]
    public string? Status { get; set; }
    [JsonPropertyName("outcome")]
    public string? Outcome { get; set; }
    [JsonPropertyName("code")]
    public string? Code { get; set; }
    [JsonPropertyName("chat_room_uuid")]
    public string? ChatRoomUuid { get; set; }
    [JsonPropertyName("chat_message_uuid")]
    public string? ChatMessageUuid { get; set; }
    [JsonPropertyName("room_seq")]
    public long? RoomSeq { get; set; }
    [JsonPropertyName("message_state_seq")]
    public long? MessageStateSeq { get; set; }
}

// {"t":"error","code":"reaction_unknown","ref":"01a1f19e-..."}
// ref is whatever the refused frame was about: an operation UUID, a client nonce, a room UUID or a message UUID
public class ErrorFrame
{
    [JsonPropertyName("code")]
    public string? Code { get; set; }
    [JsonPropertyName("ref")]
    public string? Ref { get; set; }
}

public static class ErrorCodes
{
    public const string RateLimited = "rate_limited";
    public const string Unavailable = "unavailable";
    public const string InternalError = "internal_error";
    public const string MessageStateConflict = "message_state_conflict";
    public const string OperationNotFound = "operation_not_found";
    public const string NotPermitted = "not_permitted";
    public const string RoomNotFound = "room_not_found";
    public const string InvalidRequest = "invalid_request";
    /// <summary>The other side doesn't want a side room with us, or the room isn't ours to be in</summary>
    public const string SideRoomRefused = "side_room_refused";
    public const string SideRoomFull = "side_room_full";
    public const string TooManyRooms = "too_many_rooms";
    public const string Muted = "muted";
    public const string Banned = "banned";
    public const string StreamUrlInvalid = "stream_url_invalid";

    /// <summary>The host couldn't deal with it right now. Says nothing about whether it was committed or not</summary>
    public static bool IsTransient(string? code) => code is RateLimited or Unavailable or InternalError;

    /// <summary>Codes which mean there's no point trying to join the room again</summary>
    public static bool IsRoomDenial(string? code) =>
        code is RoomNotFound or NotPermitted or SideRoomRefused or Banned or "principal_banned";

    /// <summary>
    /// What the host answers an open_side_room it won't go along with. It names no room at that point, so these come
    /// back without a ref, which is the only way to tell them apart from a refusal of something else
    /// </summary>
    public static bool IsSideRoomOpenRefusal(string? code) =>
        code is SideRoomRefused or SideRoomFull or InvalidRequest or NotPermitted or RateLimited or Muted or Banned or
            TooManyRooms or Unavailable or InternalError;
}

// {"t":"link_state","state":"frozen","frozen_since":...}
public class LinkStateFrame
{
    [JsonPropertyName("state")]
    public string? State { get; set; }
    [JsonPropertyName("frozen_since")]
    public JsonElement? FrozenSince { get; set; }
}

// {"t":"rendered","chat_room_uuid":"...","chat_message_uuid":"...","html":"<li ...>"}
// Sent when the host re-rendered a message without anything about it changing (e.g. an embed finished loading)
public class RenderedFrame
{
    [JsonPropertyName("chat_room_uuid")]
    public string? ChatRoomUuid { get; set; }
    [JsonPropertyName("chat_message_uuid")]
    public string? ChatMessageUuid { get; set; }
    [JsonPropertyName("html")]
    public string? Html { get; set; }
}
