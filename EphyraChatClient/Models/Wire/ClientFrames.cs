using System.Text.Json.Serialization;

namespace EphyraChatClient.Models.Wire;

// What we send to the chat host. Property order follows what the web client produces, not that it should matter.
// Be careful with nulls: "reason":null is sent on purpose while after_seq is left out entirely when there's no cursor

internal class PingFrame
{
    [JsonPropertyName("t")] public string T => "ping";
}

// {"t":"join","chat_room_uuid":"01a1f0f8-...","after_seq":1594}
internal class JoinFrame
{
    [JsonPropertyName("t")] public string T => "join";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("after_seq")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? AfterSeq { get; set; }
}

// {"t":"leave","chat_room_uuid":"01a1f0f8-..."}
internal class LeaveFrame
{
    [JsonPropertyName("t")] public string T => "leave";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
}

// {"t":"send","chat_room_uuid":"...","body":"jewsh content","client_nonce":"01a1f195-..."}
internal class SendFrame
{
    [JsonPropertyName("t")] public string T => "send";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("body")]
    public required string Body { get; set; }
    [JsonPropertyName("client_nonce")]
    public required string ClientNonce { get; set; }
}

internal interface IOperationFrame
{
    string ChatOperationUuid { get; }
}

// {"t":"revise","chat_message_uuid":"...","body":"...","expected_message_state_seq":1648,"reason":null,
//  "notify_author":false,"chat_operation_uuid":"22f71d67-..."}
internal class ReviseFrame : IOperationFrame
{
    [JsonPropertyName("t")] public string T => "revise";
    [JsonPropertyName("chat_message_uuid")]
    public required string ChatMessageUuid { get; set; }
    [JsonPropertyName("body")]
    public required string Body { get; set; }
    [JsonPropertyName("expected_message_state_seq")]
    public required long ExpectedMessageStateSeq { get; set; }
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
    [JsonPropertyName("notify_author")]
    public bool NotifyAuthor { get; set; }
    [JsonPropertyName("chat_operation_uuid")]
    public required string ChatOperationUuid { get; set; }
}

// {"t":"tombstone","chat_message_uuid":"...","expected_message_state_seq":6,"reason":null,"notify_author":false,
//  "chat_operation_uuid":"153ceeb7-..."}
// Also used for "restore" which is the exact same shape
internal class MessageStateFrame : IOperationFrame
{
    [JsonPropertyName("t")]
    public required string T { get; set; }
    [JsonPropertyName("chat_message_uuid")]
    public required string ChatMessageUuid { get; set; }
    [JsonPropertyName("expected_message_state_seq")]
    public required long ExpectedMessageStateSeq { get; set; }
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
    [JsonPropertyName("notify_author")]
    public bool NotifyAuthor { get; set; }
    [JsonPropertyName("chat_operation_uuid")]
    public required string ChatOperationUuid { get; set; }
}

// {"t":"motd","chat_room_uuid":"...","chat_message_uuid":"...","chat_operation_uuid":"..."}
// Pins a message as the room's message of the day. A null chat_message_uuid takes the pin down
internal class SetMotdFrame : IOperationFrame
{
    [JsonPropertyName("t")] public string T => "motd";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("chat_message_uuid")]
    public string? ChatMessageUuid { get; set; }
    [JsonPropertyName("chat_operation_uuid")]
    public required string ChatOperationUuid { get; set; }
}

// {"t":"react","chat_message_uuid":"...","reaction_code":"reaction_7"}
// A null reaction_code takes your reaction back
internal class ReactFrame
{
    [JsonPropertyName("t")] public string T => "react";
    [JsonPropertyName("chat_message_uuid")]
    public required string ChatMessageUuid { get; set; }
    [JsonPropertyName("reaction_code")]
    public string? ReactionCode { get; set; }
}

// {"t":"query_operation","chat_operation_uuid":"..."}
internal class QueryOperationFrame
{
    [JsonPropertyName("t")] public string T => "query_operation";
    [JsonPropertyName("chat_operation_uuid")]
    public required string ChatOperationUuid { get; set; }
}

// {"t":"unsubscribe","chat_room_uuid":"..."}
// Stop receiving a room on this connection. For a side room this is the one to use: "leave" ends the membership
internal class UnsubscribeFrame
{
    [JsonPropertyName("t")] public string T => "unsubscribe";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
}

// {"t":"open_side_room","principal_uuids":["019e618a-..."],"title":"only with more than one principal"}
// One principal opens (or reuses) the direct chat with them, several make a group. Never includes ourselves.
// The answer is a "joined" nobody asked for, or an "error" without a ref
internal class OpenSideRoomFrame
{
    [JsonPropertyName("t")] public string T => "open_side_room";
    [JsonPropertyName("principal_uuids")]
    public required List<string> PrincipalUuids { get; set; }
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }
}

// {"t":"invite","chat_room_uuid":"...","principal_uuid":"..."}
// Also used for "remove_member" which is the exact same shape
internal class SideRoomMemberFrame
{
    [JsonPropertyName("t")]
    public required string T { get; set; }
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("principal_uuid")]
    public required string PrincipalUuid { get; set; }
}

// {"t":"side_room_title","chat_room_uuid":"...","title":"..."}
// A null title is sent on purpose, it takes the name off again
internal class SideRoomTitleFrame
{
    [JsonPropertyName("t")] public string T => "side_room_title";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("title")]
    public string? Title { get; set; }
}

// {"t":"read","chat_room_uuid":"...","room_seq":1594}
// How far we've read a side room. The host keeps it per principal and room
internal class ReadFrame
{
    [JsonPropertyName("t")] public string T => "read";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("room_seq")]
    public required long RoomSeq { get; set; }
}

// {"t":"stream","chat_room_uuid":"...","stream_url":"https://kick.com/...","chat_operation_uuid":"..."}
// Features a stream at the top of the room. A null stream_url takes it down
internal class SetStreamFrame : IOperationFrame
{
    [JsonPropertyName("t")] public string T => "stream";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("stream_url")]
    public string? StreamUrl { get; set; }
    [JsonPropertyName("chat_operation_uuid")]
    public required string ChatOperationUuid { get; set; }
}

// {"t":"stream_watch","chat_room_uuid":"...","watching":true}
internal class StreamWatchFrame
{
    [JsonPropertyName("t")] public string T => "stream_watch";
    [JsonPropertyName("chat_room_uuid")]
    public required string ChatRoomUuid { get; set; }
    [JsonPropertyName("watching")]
    public bool Watching { get; set; }
}

// {"t":"sanction","principal_uuid":"...","chat_room_uuid":"...","sanction_kind":"mute","expires_at":1793536131,
//  "reason":null,"chat_operation_uuid":"..."}
// A null chat_room_uuid makes it apply everywhere, a null expires_at makes it permanent. Both are sent on purpose.
// The operation UUID becomes the sanction's own UUID, which is what lifting it takes
internal class SanctionFrame : IOperationFrame
{
    [JsonPropertyName("t")] public string T => "sanction";
    [JsonPropertyName("principal_uuid")]
    public required string PrincipalUuid { get; set; }
    [JsonPropertyName("chat_room_uuid")]
    public string? ChatRoomUuid { get; set; }
    [JsonPropertyName("sanction_kind")]
    public required string SanctionKind { get; set; }
    [JsonPropertyName("expires_at")]
    public long? ExpiresAt { get; set; }
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
    [JsonPropertyName("chat_operation_uuid")]
    public required string ChatOperationUuid { get; set; }
}

// {"t":"lift_sanction","chat_sanction_uuid":"...","chat_operation_uuid":"..."}
internal class LiftSanctionFrame : IOperationFrame
{
    [JsonPropertyName("t")] public string T => "lift_sanction";
    [JsonPropertyName("chat_sanction_uuid")]
    public required string ChatSanctionUuid { get; set; }
    [JsonPropertyName("chat_operation_uuid")]
    public required string ChatOperationUuid { get; set; }
}
