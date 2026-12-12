using EphyraChatClient.Models.Wire;

namespace EphyraChatClient.Models.Events;

/// <summary>
/// A stream featured at the top of a room. It takes the same spot as the message of the day: featuring a stream
/// takes the pinned message down and pinning a message takes the stream down
/// </summary>
public class ChatStreamModel
{
    public required string RoomUuid { get; set; }
    /// <summary>youtube, twitch, kick or rumble</summary>
    public required string Provider { get; set; }
    /// <summary>
    /// What the provider knows it as: a video ID for YouTube, a channel name for Twitch and Kick, an embed ID for Rumble
    /// </summary>
    public required string Source { get; set; }
    /// <summary>The URL as the host has it. May be null, the web client rebuilds it from the provider and source</summary>
    public string? Url { get; set; }
}

/// <summary>
/// Somebody got sanctioned (muted) or had a sanction lifted. The host doesn't document what these entries carry, so
/// anything here other than the room and the kind of entry may be null. <see cref="Entry"/> has everything it sent
/// </summary>
public class ChatSanctionModel
{
    public required string RoomUuid { get; set; }
    public long RoomSeq { get; set; }
    /// <summary>False for a sanction being applied, true for one being lifted</summary>
    public bool Lifted { get; set; }
    public string? SanctionUuid { get; set; }
    /// <summary>Who it applies to</summary>
    public string? PrincipalUuid { get; set; }
    /// <summary>Who did it</summary>
    public string? ActorPrincipalUuid { get; set; }
    /// <summary>mute is the only kind the web client knows</summary>
    public string? SanctionKind { get; set; }
    /// <summary>Null if it's permanent (or the host didn't say)</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset? At { get; set; }
    public ChatEntryOrigin Origin { get; set; }
    public required EntryFrame Entry { get; set; }
}
