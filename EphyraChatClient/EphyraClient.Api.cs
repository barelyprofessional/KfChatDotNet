using System.Net;
using System.Text;
using System.Text.Json;
using EphyraChatClient.Internal;
using EphyraChatClient.Models.Events;
using EphyraChatClient.Models.Wire;

namespace EphyraChatClient;

// The half of the client you call into: rooms, posting, editing, deleting, reacting and the REST lookups
public partial class EphyraClient
{
    #region Rooms

    /// <summary>
    /// Join a room and keep it joined across reconnects. Fine to call before the client is connected, the join goes
    /// out as soon as it can. On a reconnect the room is rejoined from the last entry seen, so nothing gets missed or
    /// delivered twice
    /// </summary>
    public void JoinRoom(string roomUuid)
    {
        _ = JoinRoomAsync(roomUuid);
    }

    /// <returns>True if the join was sent, false if it'll be sent once connected. OnRoomJoined tells you when you're in</returns>
    public async Task<bool> JoinRoomAsync(string roomUuid)
    {
        lock (_stateLock)
        {
            var room = GetRoom(roomUuid);
            room.Desired = true;
            if (room.Joined || room.Joining) return true;
        }

        if (!IsConnected()) return false;
        return await SendJoinAsync(roomUuid, false);
    }

    /// <summary>
    /// Join a room, keep it joined like <see cref="JoinRoom"/> does, and wait until the host says we're in
    /// </summary>
    /// <returns>
    /// True once joined. False if the host turned the join down for good or it didn't happen within the timeout (in
    /// which case the client keeps at it, and OnRoomJoined still fires when it gets there)
    /// </returns>
    public async Task<bool> JoinRoomAndWaitAsync(string roomUuid, TimeSpan timeout, CancellationToken ct = default)
    {
        if (IsJoined(roomUuid)) return true;
        var waiter = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_stateLock)
        {
            (GetRoom(roomUuid).JoinWaiters ??= []).Add(waiter);
        }

        try
        {
            await JoinRoomAsync(roomUuid);
            // It may have been joined between looking and starting to wait
            if (IsJoined(roomUuid)) return true;
            return await waiter.Task.WaitAsync(timeout, ct) == null;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            lock (_stateLock)
            {
                if (_rooms.TryGetValue(roomUuid, out var room)) room.JoinWaiters?.Remove(waiter);
            }
        }
    }

    /// <summary>
    /// Leave a room. Mind that for a side room this ends your membership of it: you're out of the direct chat or the
    /// group for good and the others are told so. To merely stop receiving one use <see cref="UnsubscribeRoomAsync"/>
    /// </summary>
    public async Task LeaveRoomAsync(string roomUuid)
    {
        lock (_stateLock)
        {
            var room = GetRoom(roomUuid);
            room.Desired = false;
            room.Joined = false;
            room.Joining = false;
            if (room.IsSide)
            {
                room.SideRoom = null;
                room.LastSeq = null;
            }
        }

        await SendFrameAsync(new LeaveFrame { ChatRoomUuid = roomUuid });
    }

    /// <summary>
    /// Stop receiving a side room on this connection without leaving it. You're still a member, OnSideRoomChanged
    /// still says when somebody posts in it, and joining it again picks up where you left off. Listed rooms don't
    /// have this, for those there's only <see cref="LeaveRoomAsync"/>
    /// </summary>
    public async Task UnsubscribeRoomAsync(string roomUuid)
    {
        lock (_stateLock)
        {
            var room = GetRoom(roomUuid);
            room.Desired = false;
            room.Joined = false;
            room.Joining = false;
        }

        // The host doesn't answer this one
        await SendFrameAsync(new UnsubscribeFrame { ChatRoomUuid = roomUuid });
    }

    /// <summary>
    /// Forget where we were up to in a room. The next join gets the regular backlog instead of a replay from the cursor
    /// </summary>
    public void ResetRoomCursor(string roomUuid)
    {
        lock (_stateLock)
        {
            GetRoom(roomUuid).LastSeq = null;
        }
    }

    /// <summary>
    /// Sequence of the last entry received for a room, null if nothing has been yet
    /// </summary>
    public long? GetRoomCursor(string roomUuid)
    {
        lock (_stateLock)
        {
            return _rooms.TryGetValue(roomUuid, out var room) ? room.LastSeq : null;
        }
    }

    /// <summary>
    /// Tell the client where you were up to in a room, e.g. from a previous run. Only has an effect before the room is joined
    /// </summary>
    public void SetRoomCursor(string roomUuid, long lastSeq)
    {
        lock (_stateLock)
        {
            GetRoom(roomUuid).LastSeq = lastSeq;
        }
    }

    /// <summary>
    /// Who's in a room right now according to the last presence list the host sent
    /// </summary>
    public List<ChatPrincipalModel> GetPresence(string roomUuid)
    {
        lock (_stateLock)
        {
            return _rooms.TryGetValue(roomUuid, out var room) ? room.Presence.Values.ToList() : [];
        }
    }

    /// <summary>
    /// The room's message of the day, which is one of its messages pinned to the top. Null if nothing is pinned or the
    /// room hasn't been joined yet
    /// </summary>
    public ChatMotdModel? GetMotd(string roomUuid)
    {
        lock (_stateLock)
        {
            return _rooms.TryGetValue(roomUuid, out var room) ? room.Motd : null;
        }
    }

    /// <summary>
    /// The stream featured at the top of a room. Null if there isn't one or the room hasn't been joined yet
    /// </summary>
    public ChatStreamModel? GetStream(string roomUuid)
    {
        lock (_stateLock)
        {
            return _rooms.TryGetValue(roomUuid, out var room) ? room.Stream : null;
        }
    }

    /// <summary>
    /// How many guests have a room's featured stream open according to the last presence list. Members who are
    /// watching are in <see cref="GetPresence"/> with Watching set, guests only ever get counted
    /// </summary>
    public int GetWatchingGuests(string roomUuid)
    {
        lock (_stateLock)
        {
            return _rooms.TryGetValue(roomUuid, out var room) ? room.WatchingGuests : 0;
        }
    }

    /// <summary>
    /// What's known about a side room: whether it's a direct chat or a group and who's in it. Null if the room isn't
    /// a side room, or it's one this client hasn't been subscribed to since it started (the host only says who's in
    /// a side room when it's joined, <see cref="GetSideRoomAsync"/> asks it outright)
    /// </summary>
    public ChatSideRoomModel? GetSideRoom(string roomUuid)
    {
        lock (_stateLock)
        {
            return _rooms.TryGetValue(roomUuid, out var room) ? room.SideRoom : null;
        }
    }

    /// <summary>
    /// The direct chat with somebody, if this client has been subscribed to it since it started. Null doesn't mean
    /// there isn't one, <see cref="OpenDirectRoomAsync"/> finds it or makes it
    /// </summary>
    public ChatSideRoomModel? FindDirectRoom(string principalUuid)
    {
        lock (_stateLock)
        {
            return _rooms.Values.Select(room => room.SideRoom).FirstOrDefault(sideRoom =>
                sideRoom is { Kind: ChatSideRoomKind.Direct } && sideRoom.Members.Any(member =>
                    string.Equals(member.PrincipalUuid, principalUuid, StringComparison.OrdinalIgnoreCase)) &&
                !string.Equals(principalUuid, PrincipalUuid, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Look up anyone this client has come across, whether through a presence list or because they posted
    /// </summary>
    public ChatPrincipalModel? FindPrincipal(string principalUuid)
    {
        return _directory.GetValueOrDefault(principalUuid);
    }

    private async Task<bool> SendJoinAsync(string roomUuid, bool fresh)
    {
        var frame = new JoinFrame { ChatRoomUuid = roomUuid };
        lock (_stateLock)
        {
            var room = GetRoom(roomUuid);
            if (!fresh) frame.AfterSeq = room.LastSeq;
            room.Joining = true;
            room.JoinSentWithCursor = frame.AfterSeq != null;
        }

        _logger.Debug($"Joining {roomUuid}, after_seq => {frame.AfterSeq}");
        if (await SendFrameAsync(frame)) return true;
        lock (_stateLock)
        {
            GetRoom(roomUuid).Joining = false;
        }

        return false;
    }

    #endregion

    #region Sending

    /// <summary>
    /// A nonce for <see cref="SendMessageAsync"/>. Has to be a UUIDv7 as the host uses the timestamp inside it to
    /// enforce a ten-minute window within which resending the same nonce doesn't post the message twice
    /// </summary>
    public static string NewClientNonce() => Guid.CreateVersion7().ToString();

    /// <summary>
    /// Post a message to a room. Doesn't wait around for it to show up: the message comes back through
    /// OnMessagePosted carrying the same ClientNonce, or OnError fires with the nonce as its Ref if the host refuses it
    /// </summary>
    /// <param name="roomUuid">
    /// Room to post to, listed or side. You have to be joined to it or you'd never see the echo. For a side room that
    /// means subscribed: <see cref="OpenDirectRoomAsync"/> and <see cref="JoinRoomAndWaitAsync"/> both leave you that way
    /// </param>
    /// <param name="body">BBCode</param>
    /// <param name="clientNonce">From <see cref="NewClientNonce"/>. Sending the same nonce again is safe, the host posts it once</param>
    /// <param name="ct">Cancellation token</param>
    /// <returns>
    /// False if it couldn't be sent: not connected, not in the room, link frozen, the message is too big, or the host
    /// is rate limiting us and it would have had to wait longer than the command timeout for its turn
    /// </returns>
    public async Task<bool> SendMessageAsync(string roomUuid, string body, string clientNonce, CancellationToken ct = default)
    {
        if (!IsJoined(roomUuid))
        {
            _logger.Debug($"Not sending to {roomUuid} as we're not in it right now");
            return false;
        }

        _logger.Debug($"Sending '{body}' to {roomUuid} with nonce {clientNonce}");
        lock (_stateLock)
        {
            // Talking in a side room counts as it being in use
            if (_rooms.TryGetValue(roomUuid, out var room)) room.LastActivity = DateTime.UtcNow;
        }

        var outcome = await SendPacedAsync(new SendFrame { ChatRoomUuid = roomUuid, Body = body, ClientNonce = clientNonce },
            DateTime.UtcNow + _config.CommandTimeout, ct);
        return outcome == SendOutcome.Sent;
    }

    /// <summary>
    /// Edit a message. Waits for the host to confirm, so by the time this returns you know whether it worked.
    /// Edits to the same message are sent one after another in the order they were made
    /// </summary>
    /// <param name="messageUuid">UUID of the message to edit</param>
    /// <param name="newMessage">Replacement BBCode</param>
    /// <param name="reason">Reason to record, only relevant when editing someone else's message</param>
    /// <param name="notifyAuthor">Whether the author is told about it, only relevant when editing someone else's message</param>
    /// <param name="ct">Cancellation token</param>
    public Task<ChatCommandResultModel> EditMessageAsync(string messageUuid, string newMessage, string? reason = null,
        bool notifyAuthor = false, CancellationToken ct = default)
    {
        _logger.Debug($"Editing {messageUuid} with '{newMessage}'");
        return RunMessageOperationAsync(messageUuid, (stateSeq, operationUuid) => new ReviseFrame
        {
            ChatMessageUuid = messageUuid,
            Body = newMessage,
            ExpectedMessageStateSeq = stateSeq,
            Reason = reason,
            NotifyAuthor = notifyAuthor,
            ChatOperationUuid = operationUuid
        }, true, ct);
    }

    /// <summary>
    /// Delete (tombstone) a message. Waits for the host to confirm
    /// </summary>
    public Task<ChatCommandResultModel> DeleteMessageAsync(string messageUuid, string? reason = null,
        bool notifyAuthor = false, CancellationToken ct = default)
    {
        _logger.Debug($"Deleting {messageUuid}");
        return RunMessageOperationAsync(messageUuid, (stateSeq, operationUuid) => new MessageStateFrame
        {
            T = "tombstone",
            ChatMessageUuid = messageUuid,
            ExpectedMessageStateSeq = stateSeq,
            Reason = reason,
            NotifyAuthor = notifyAuthor,
            ChatOperationUuid = operationUuid
        }, false, ct);
    }

    /// <summary>
    /// Bring a tombstoned message back. Needs the permission to do so
    /// </summary>
    public Task<ChatCommandResultModel> RestoreMessageAsync(string messageUuid, string? reason = null,
        bool notifyAuthor = false, CancellationToken ct = default)
    {
        _logger.Debug($"Restoring {messageUuid}");
        return RunMessageOperationAsync(messageUuid, (stateSeq, operationUuid) => new MessageStateFrame
        {
            T = "restore",
            ChatMessageUuid = messageUuid,
            ExpectedMessageStateSeq = stateSeq,
            Reason = reason,
            NotifyAuthor = notifyAuthor,
            ChatOperationUuid = operationUuid
        }, false, ct);
    }

    /// <summary>
    /// Pin a message as the room's message of the day, or take the pin down. Waits for the host to confirm. Needs
    /// the permission to do so, and only listed rooms have one (side rooms don't). The pin shares its spot with the
    /// featured stream (<see cref="SetStreamAsync"/>), so pinning a message takes a featured stream down
    /// </summary>
    /// <param name="roomUuid">Room to set it for</param>
    /// <param name="messageUuid">A message in that room which hasn't been deleted. Null takes the current pin down</param>
    /// <param name="ct">Cancellation token</param>
    public async Task<ChatCommandResultModel> SetMotdAsync(string roomUuid, string? messageUuid, CancellationToken ct = default)
    {
        if (!IsConnected())
        {
            return new ChatCommandResultModel { Status = ChatCommandStatus.NotConnected, MessageUuid = messageUuid };
        }

        _logger.Debug($"Setting the MOTD of {roomUuid} to {messageUuid ?? "nothing"}");
        var result = await ExecuteOperationAsync(new SetMotdFrame
        {
            ChatRoomUuid = roomUuid, ChatMessageUuid = messageUuid, ChatOperationUuid = Guid.NewGuid().ToString()
        }, messageUuid, ct);
        if (!result.Success)
        {
            _logger.Error($"Couldn't set the MOTD of {roomUuid}. Status => {result.Status}; Code => {result.Code}");
        }

        return result;
    }

    /// <summary>
    /// React to a message. Not confirmed directly: success shows up as OnReaction, failure as OnError with the message
    /// UUID as its Ref (e.g. reaction_unknown)
    /// </summary>
    /// <param name="messageUuid">Message to react to</param>
    /// <param name="reactionCode">Something like reaction_7. Null takes your reaction back</param>
    /// <param name="ct">Cancellation token</param>
    public async Task<bool> ReactAsync(string messageUuid, string? reactionCode, CancellationToken ct = default)
    {
        _logger.Debug($"Reacting to {messageUuid} with {reactionCode}");
        var outcome = await SendPacedAsync(new ReactFrame { ChatMessageUuid = messageUuid, ReactionCode = reactionCode },
            DateTime.UtcNow + _config.CommandTimeout, ct);
        return outcome == SendOutcome.Sent;
    }

    /// <summary>
    /// Feature a stream at the top of a room, or take the featured stream down. Waits for the host to confirm. Needs
    /// the permission to do so. The stream shares its spot with the message of the day, so featuring one takes the
    /// pinned message down
    /// </summary>
    /// <param name="roomUuid">Room to set it for</param>
    /// <param name="streamUrl">
    /// Link to a YouTube, Twitch, Kick or Rumble stream, at most 512 bytes. The host works out which it is and refuses
    /// what it can't make sense of (stream_url_invalid). It never fetches anything, so for Rumble it has to be the
    /// embed link (https://rumble.com/embed/v.../), not the link to the video's page. Null takes the stream down
    /// </param>
    /// <param name="ct">Cancellation token</param>
    public async Task<ChatCommandResultModel> SetStreamAsync(string roomUuid, string? streamUrl, CancellationToken ct = default)
    {
        streamUrl = streamUrl?.Trim();
        if (streamUrl != null && (streamUrl.Length == 0 || Encoding.UTF8.GetByteCount(streamUrl) > MaxStreamUrlBytes))
        {
            // The web client doesn't bother the host with these either
            return new ChatCommandResultModel { Status = ChatCommandStatus.Refused, Code = ErrorCodes.StreamUrlInvalid };
        }

        if (!IsConnected()) return new ChatCommandResultModel { Status = ChatCommandStatus.NotConnected };
        _logger.Debug($"Setting the featured stream of {roomUuid} to {streamUrl ?? "nothing"}");
        var result = await ExecuteOperationAsync(new SetStreamFrame
        {
            ChatRoomUuid = roomUuid, StreamUrl = streamUrl, ChatOperationUuid = Guid.NewGuid().ToString()
        }, null, ct);
        if (!result.Success)
        {
            _logger.Error($"Couldn't set the featured stream of {roomUuid}. Status => {result.Status}; Code => {result.Code}");
        }

        return result;
    }

    /// <summary>Longest stream URL the host takes, in bytes</summary>
    public const int MaxStreamUrlBytes = 512;

    /// <summary>
    /// Tell the host whether we're watching a room's featured stream, which is what puts us in the watching count
    /// everybody sees. It's forgotten when the connection drops or the room is rejoined, say it again after
    /// OnRoomJoined if it's meant to stick
    /// </summary>
    public Task<bool> SetStreamWatchingAsync(string roomUuid, bool watching, CancellationToken ct = default)
    {
        return SendFrameAsync(new StreamWatchFrame { ChatRoomUuid = roomUuid, Watching = watching }, ct);
    }

    /// <summary>
    /// Sanction somebody, which as far as anyone knows means mute them. Waits for the host to confirm. Needs the
    /// permission to do so
    /// </summary>
    /// <param name="principalUuid">Who to sanction</param>
    /// <param name="roomUuid">Room it applies in. Null makes it apply everywhere</param>
    /// <param name="expiresAt">When it runs out. Null makes it permanent</param>
    /// <param name="reason">Reason to record</param>
    /// <param name="sanctionKind">mute is the only kind the web client knows</param>
    /// <param name="ct">Cancellation token</param>
    /// <returns>
    /// The result's OperationUuid is the UUID of the sanction, which is what <see cref="LiftSanctionAsync"/> takes
    /// </returns>
    public async Task<ChatCommandResultModel> SanctionAsync(string principalUuid, string? roomUuid, DateTimeOffset? expiresAt = null,
        string? reason = null, string sanctionKind = "mute", CancellationToken ct = default)
    {
        // The host answers a malformed one of these with an error that doesn't say what it's about, so the operation
        // would sit there getting resent until it timed out. The web client turns them away itself for the same reason
        if (!IsCanonicalUuid(principalUuid) || (roomUuid != null && !IsCanonicalUuid(roomUuid)) ||
            expiresAt?.ToUnixTimeSeconds() <= 0 || string.IsNullOrWhiteSpace(sanctionKind))
        {
            return new ChatCommandResultModel { Status = ChatCommandStatus.Refused, Code = ErrorCodes.InvalidRequest };
        }

        if (!IsConnected()) return new ChatCommandResultModel { Status = ChatCommandStatus.NotConnected };
        _logger.Debug($"Sanctioning {principalUuid} ({sanctionKind}) in {roomUuid ?? "every room"} until {expiresAt?.ToString("o") ?? "further notice"}");
        var result = await ExecuteOperationAsync(new SanctionFrame
        {
            PrincipalUuid = principalUuid,
            ChatRoomUuid = roomUuid,
            SanctionKind = sanctionKind,
            ExpiresAt = expiresAt?.ToUnixTimeSeconds(),
            Reason = string.IsNullOrEmpty(reason) ? null : reason,
            ChatOperationUuid = Guid.NewGuid().ToString()
        }, null, ct);
        if (!result.Success)
        {
            _logger.Error($"Couldn't sanction {principalUuid}. Status => {result.Status}; Code => {result.Code}");
        }

        return result;
    }

    /// <summary>
    /// Lift a sanction. Waits for the host to confirm. The host answers not_permitted both for a sanction that isn't
    /// ours to lift and for one that doesn't exist, it won't say which
    /// </summary>
    /// <param name="sanctionUuid">UUID of the sanction, which is the OperationUuid <see cref="SanctionAsync"/> returned</param>
    /// <param name="ct">Cancellation token</param>
    public async Task<ChatCommandResultModel> LiftSanctionAsync(string sanctionUuid, CancellationToken ct = default)
    {
        // Same as for SanctionAsync: a malformed UUID would never get an answer that can be tied back to this
        if (!IsCanonicalUuid(sanctionUuid))
        {
            return new ChatCommandResultModel { Status = ChatCommandStatus.Refused, Code = ErrorCodes.InvalidRequest };
        }

        if (!IsConnected()) return new ChatCommandResultModel { Status = ChatCommandStatus.NotConnected };
        _logger.Debug($"Lifting sanction {sanctionUuid}");
        var result = await ExecuteOperationAsync(new LiftSanctionFrame
        {
            ChatSanctionUuid = sanctionUuid, ChatOperationUuid = Guid.NewGuid().ToString()
        }, null, ct);
        if (!result.Success)
        {
            _logger.Error($"Couldn't lift sanction {sanctionUuid}. Status => {result.Status}; Code => {result.Code}");
        }

        return result;
    }

    // 8-4-4-4-12 hex digits and nothing else, which is the only way the host takes them
    private static bool IsCanonicalUuid(string? value) => value is { Length: 36 } && Guid.TryParseExact(value, "D", out _);

    #endregion

    #region Side rooms

    /// <summary>
    /// Open the direct chat with somebody, or find the one there already is: there's only ever one per pair of people.
    /// This is what took the place of whispers. Leaves this connection subscribed to the room, so the next thing to
    /// do is <see cref="SendMessageAsync"/> to the room it returns
    /// </summary>
    /// <param name="principalUuid">Who to talk to. Not ourselves</param>
    /// <param name="ct">Cancellation token</param>
    public Task<ChatSideRoomOpenResultModel> OpenDirectRoomAsync(string principalUuid, CancellationToken ct = default)
    {
        return OpenSideRoomAsync([principalUuid], null, ct);
    }

    /// <summary>
    /// Open a side room. With one other person it's the direct chat with them (see <see cref="OpenDirectRoomAsync"/>),
    /// with several it's a new group which we own. Leaves this connection subscribed to the room
    /// </summary>
    /// <param name="principalUuids">Who to open it with, ourselves not included</param>
    /// <param name="title">A name for the group. Ignored for a direct chat, those don't have one</param>
    /// <param name="ct">Cancellation token</param>
    public async Task<ChatSideRoomOpenResultModel> OpenSideRoomAsync(IEnumerable<string> principalUuids, string? title = null,
        CancellationToken ct = default)
    {
        var principals = principalUuids.Where(principal => !string.IsNullOrWhiteSpace(principal))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // The host won't open a room with ourselves in the list, and the web client doesn't even ask
        if (principals.Count == 0 || principals.Any(principal => !IsCanonicalUuid(principal) ||
                                                                 string.Equals(principal, PrincipalUuid, StringComparison.OrdinalIgnoreCase)))
        {
            return new ChatSideRoomOpenResultModel { Status = ChatSideRoomOpenStatus.Refused, Code = ErrorCodes.InvalidRequest };
        }

        if (!IsConnected()) return new ChatSideRoomOpenResultModel { Status = ChatSideRoomOpenStatus.NotConnected };
        if (principals.Count == 1 && FindDirectRoom(principals[0]) is { } existing && IsJoined(existing.RoomUuid))
        {
            return new ChatSideRoomOpenResultModel { Status = ChatSideRoomOpenStatus.Opened, Room = existing };
        }

        title = string.IsNullOrWhiteSpace(title) || principals.Count == 1 ? null : title.Trim();
        try
        {
            await _sideRoomOpenLock.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return new ChatSideRoomOpenResultModel { Status = ChatSideRoomOpenStatus.TimedOut };
        }

        try
        {
            var pending = new PendingSideRoomOpen(principals);
            _pendingSideRoomOpen = pending;
            _logger.Debug($"Opening a side room with {string.Join(", ", principals)}");
            var outcome = await SendPacedAsync(new OpenSideRoomFrame { PrincipalUuids = principals, Title = title },
                DateTime.UtcNow + _config.CommandTimeout, ct);
            if (outcome != SendOutcome.Sent)
            {
                return new ChatSideRoomOpenResultModel
                {
                    Status = outcome == SendOutcome.RateLimited ? ChatSideRoomOpenStatus.RateLimited : ChatSideRoomOpenStatus.NotConnected,
                    Code = outcome == SendOutcome.RateLimited ? ErrorCodes.RateLimited : null
                };
            }

            ChatSideRoomModel? room;
            string? code;
            try
            {
                (room, code) = await pending.Answer.Task.WaitAsync(SideRoomOpenTimeout, ct);
            }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException)
            {
                _logger.Error($"Chat host never answered the request to open a side room with {string.Join(", ", principals)}");
                return new ChatSideRoomOpenResultModel { Status = ChatSideRoomOpenStatus.TimedOut };
            }

            if (room == null)
            {
                _logger.Error($"Couldn't open a side room with {string.Join(", ", principals)}: {code}");
                return new ChatSideRoomOpenResultModel
                {
                    Status = code switch
                    {
                        "disconnected" => ChatSideRoomOpenStatus.NotConnected,
                        ErrorCodes.RateLimited => ChatSideRoomOpenStatus.RateLimited,
                        _ => ChatSideRoomOpenStatus.Refused
                    },
                    Code = code
                };
            }

            lock (_stateLock)
            {
                // Somebody wanted this room, so it gets rejoined after a reconnect like any other
                var state = GetRoom(room.RoomUuid);
                state.Desired = true;
                state.LastActivity = DateTime.UtcNow;
            }

            return new ChatSideRoomOpenResultModel { Status = ChatSideRoomOpenStatus.Opened, Room = room };
        }
        finally
        {
            _pendingSideRoomOpen = null;
            _sideRoomOpenLock.Release();
        }
    }

    /// <summary>
    /// Add somebody to a group. Not confirmed directly: success shows up as OnSideRoomEvent (if subscribed to the
    /// room) and OnSideRoomChanged, failure as OnError
    /// </summary>
    /// <returns>False if it couldn't be sent</returns>
    public async Task<bool> InviteToSideRoomAsync(string roomUuid, string principalUuid, CancellationToken ct = default)
    {
        var outcome = await SendPacedAsync(new SideRoomMemberFrame { T = "invite", ChatRoomUuid = roomUuid, PrincipalUuid = principalUuid },
            DateTime.UtcNow + _config.CommandTimeout, ct);
        return outcome == SendOutcome.Sent;
    }

    /// <summary>
    /// Throw somebody out of a group we own. Not confirmed directly, same as <see cref="InviteToSideRoomAsync"/>
    /// </summary>
    /// <returns>False if it couldn't be sent</returns>
    public async Task<bool> RemoveSideRoomMemberAsync(string roomUuid, string principalUuid, CancellationToken ct = default)
    {
        var outcome = await SendPacedAsync(new SideRoomMemberFrame { T = "remove_member", ChatRoomUuid = roomUuid, PrincipalUuid = principalUuid },
            DateTime.UtcNow + _config.CommandTimeout, ct);
        return outcome == SendOutcome.Sent;
    }

    /// <summary>
    /// Name a group, or take its name off again (null or empty). Not confirmed directly, same as <see cref="InviteToSideRoomAsync"/>
    /// </summary>
    /// <returns>False if it couldn't be sent</returns>
    public async Task<bool> SetSideRoomTitleAsync(string roomUuid, string? title, CancellationToken ct = default)
    {
        title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        var outcome = await SendPacedAsync(new SideRoomTitleFrame { ChatRoomUuid = roomUuid, Title = title },
            DateTime.UtcNow + _config.CommandTimeout, ct);
        return outcome == SendOutcome.Sent;
    }

    /// <summary>
    /// Tell the host how far we've read a side room, which is what clears its unread mark for our account everywhere
    /// it's logged in. Only ever moves forward, never goes past the newest entry received, and is sent at most once a
    /// second per room (the latest position asked for in that second is the one that goes out). Listed rooms don't
    /// have read positions, for those this does nothing
    /// </summary>
    public Task MarkReadAsync(string roomUuid, long roomSeq)
    {
        TimeSpan delay;
        lock (_stateLock)
        {
            if (!_rooms.TryGetValue(roomUuid, out var room) || !room.IsSide) return Task.CompletedTask;
            if (room.LastSeq != null && roomSeq > room.LastSeq) roomSeq = room.LastSeq.Value;
            if (!_readPositions.TryGetValue(roomUuid, out var position))
            {
                _readPositions[roomUuid] = position = new ReadPosition { Sent = room.SideRoom?.ReadSeq ?? 0 };
            }

            if (roomSeq <= Math.Max(position.Sent, position.Wanted)) return Task.CompletedTask;
            position.Wanted = roomSeq;
            if (position.Scheduled) return Task.CompletedTask;
            position.Scheduled = true;
            delay = position.NextSend - DateTime.UtcNow;
        }

        return SendReadPositionAsync(roomUuid, delay);
    }

    private async Task SendReadPositionAsync(string roomUuid, TimeSpan delay)
    {
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            long seq;
            long previous;
            lock (_stateLock)
            {
                if (!_readPositions.TryGetValue(roomUuid, out var position)) return;
                position.Scheduled = false;
                if (position.Wanted <= position.Sent) return;
                previous = position.Sent;
                seq = position.Sent = position.Wanted;
                position.NextSend = DateTime.UtcNow + TimeSpan.FromSeconds(1);
            }

            if (await SendFrameAsync(new ReadFrame { ChatRoomUuid = roomUuid, RoomSeq = seq }))
            {
                lock (_stateLock)
                {
                    if (_rooms.TryGetValue(roomUuid, out var room) && room.SideRoom is { } sideRoom && seq > (sideRoom.ReadSeq ?? 0))
                    {
                        room.SideRoom = CopySideRoom(sideRoom, readSeq: seq);
                    }
                }

                return;
            }

            lock (_stateLock)
            {
                // Never went out, so the next call for this room gets to try it again. Unless something newer has
                // been asked for in the meantime, that one is already on its way
                if (_readPositions.TryGetValue(roomUuid, out var position))
                {
                    if (position.Sent == seq) position.Sent = previous;
                    if (position.Wanted == seq) position.Wanted = previous;
                }
            }
        }
        catch (Exception e)
        {
            _logger.Debug(e, $"Failed to send the read position of {roomUuid}");
        }
    }

    #endregion

    #region Operations

    private async Task<ChatCommandResultModel> RunMessageOperationAsync(string messageUuid,
        Func<long, string, IOperationFrame> frameFactory, bool supersedable, CancellationToken ct)
    {
        if (!IsConnected())
        {
            return new ChatCommandResultModel { Status = ChatCommandStatus.NotConnected, MessageUuid = messageUuid };
        }

        var ticket = _latestChange.AddOrUpdate(messageUuid, 1, (_, latest) => latest + 1);
        try
        {
            // Each operation needs the state sequence the previous one left behind, so one at a time per message
            using var _ = await _messageLocks.AcquireAsync(messageUuid, ct);
            // Something that edits a message faster than the host takes the edits (or while we're backing off from a
            // rate limit) ends up with a queue of them. Only the newest matters, the rest would just be overwritten
            // a moment later, and sending them anyway is what gets us rate limited in the first place. The entry is
            // gone once the newest change has been through, so not finding one means the same thing
            if (supersedable && (!_latestChange.TryGetValue(messageUuid, out var latest) || latest != ticket))
            {
                _logger.Debug($"Not sending an edit of {messageUuid} as there's a newer change waiting behind it");
                return new ChatCommandResultModel { Status = ChatCommandStatus.Superseded, MessageUuid = messageUuid };
            }

            return await RunMessageOperationLockedAsync(messageUuid, frameFactory, ct);
        }
        finally
        {
            // Only goes if nothing newer has come along since
            _latestChange.TryRemove(new KeyValuePair<string, long>(messageUuid, ticket));
        }
    }

    private async Task<ChatCommandResultModel> RunMessageOperationLockedAsync(string messageUuid,
        Func<long, string, IOperationFrame> frameFactory, CancellationToken ct)
    {
        var result = new ChatCommandResultModel { Status = ChatCommandStatus.UnknownMessage, MessageUuid = messageUuid };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var stateSeq = _messageStates.Get(messageUuid);
            if (stateSeq == null)
            {
                // Not something we've seen go past (posted before we started, most likely) so ask the host
                try
                {
                    stateSeq = (await GetMessageAsync(messageUuid, ct))?.MessageStateSeq;
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.Error($"Failed to look up the state of {messageUuid}");
                    _logger.Error(e);
                }

                if (stateSeq == null)
                {
                    _logger.Error($"Don't know the state of {messageUuid} so can't do anything to it");
                    return new ChatCommandResultModel { Status = ChatCommandStatus.UnknownMessage, MessageUuid = messageUuid, Code = "message_not_found" };
                }

                _messageStates.Update(messageUuid, stateSeq);
            }

            result = await ExecuteOperationAsync(frameFactory(stateSeq.Value, Guid.NewGuid().ToString()), messageUuid, ct);
            if (result.Status != ChatCommandStatus.Conflict) break;
            // Somebody else got in first (a moderator, or an edit made from a browser). Forget what we thought we knew
            // and let the next pass ask the host for the real state
            _logger.Info($"State of {messageUuid} wasn't what we expected ({stateSeq})" + (attempt == 0 ? ", retrying with fresh state" : string.Empty));
            _messageStates.Remove(messageUuid);
        }

        if (!result.Success)
        {
            _logger.Error($"Operation on {messageUuid} didn't go through. Status => {result.Status}; Code => {result.Code}");
        }

        return result;
    }

    private async Task<ChatCommandResultModel> ExecuteOperationAsync(IOperationFrame frame, string? messageUuid, CancellationToken ct)
    {
        var result = await ExecuteOperationCoreAsync(frame, messageUuid, ct);
        result.OperationUuid = frame.ChatOperationUuid;
        return result;
    }

    private async Task<ChatCommandResultModel> ExecuteOperationCoreAsync(IOperationFrame frame, string? messageUuid, CancellationToken ct)
    {
        var operation = new PendingOperation(frame);
        _operations[frame.ChatOperationUuid] = operation;
        try
        {
            var deadline = DateTime.UtcNow + _config.CommandTimeout;
            // Whether the host is known not to have applied the operation as things stand
            var turnedAway = false;
            var sent = await SendOperationAsync(operation, false, deadline, ct);
            if (sent != SendOutcome.Sent) return OperationNotSent(sent, messageUuid);
            // How long to go without hearing anything before asking the host what happened to it
            var silence = TimeSpan.FromSeconds(3);
            // How long to leave it before asking again after the host said it was having trouble
            var pause = TimeSpan.FromSeconds(1);
            while (operation.Reply == null)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) return OperationGaveUp(turnedAway, messageUuid);
                var signal = await NextOperationSignalAsync(operation, remaining < silence ? remaining : silence, ct);
                // Anything sent this close to the deadline wouldn't get its answer in time anyway. This is also what
                // stops the tail end of the timeout turning into a burst of queries
                var worthSending = deadline - DateTime.UtcNow > TimeSpan.FromSeconds(1);
                switch (signal)
                {
                    case PendingOperation.Completed:
                        continue;
                    case null:
                        // Nothing at all. The ack may have gone missing or the host may be sitting on it ("pending")
                        if (!worthSending) continue;
                        silence *= 2;
                        sent = await SendOperationAsync(operation, true, deadline, ct);
                        break;
                    case ErrorCodes.OperationNotFound:
                        // We asked after it and the host has never heard of it, so it never arrived
                        turnedAway = true;
                        if (!worthSending) continue;
                        sent = await SendOperationAsync(operation, false, deadline, ct);
                        break;
                    case ErrorCodes.RateLimited when !operation.AwaitingQuery:
                        // Turned away at the door, so it definitely wasn't applied. Sending it again means waiting for
                        // a turn, and turns aren't being handed out until the back-off is over
                        turnedAway = true;
                        if (!worthSending) continue;
                        sent = await SendOperationAsync(operation, false, deadline, ct);
                        break;
                    default:
                        // The host had trouble with it (or with us asking after it) and there's no telling whether it
                        // was applied. Give it a moment that gets longer every time, then ask
                        if (!operation.AwaitingQuery) turnedAway = false;
                        var wait = deadline - DateTime.UtcNow - TimeSpan.FromSeconds(1);
                        if (wait <= TimeSpan.Zero) continue;
                        await Task.Delay(wait < pause ? wait : pause, ct);
                        pause *= 2;
                        if (operation.Reply != null) continue;
                        sent = await SendOperationAsync(operation, true, deadline, ct);
                        break;
                }

                if (sent == SendOutcome.NotConnected && operation.Reply == null) return OperationNotSent(sent, messageUuid);
                // Its turn wouldn't come before the deadline, and the host is known not to have applied it, so there's
                // nothing to hang around for. If it isn't known, the loop waits out what's left in case an answer to
                // something sent earlier still turns up
                if (sent == SendOutcome.RateLimited && turnedAway) return OperationGaveUp(true, messageUuid);
            }

            var reply = operation.Reply;
            if (reply.Ack != null)
            {
                return new ChatCommandResultModel
                {
                    Status = reply.Ack.Status switch
                    {
                        "applied" => ChatCommandStatus.Applied,
                        "conflict" => ChatCommandStatus.Conflict,
                        _ => ChatCommandStatus.Refused
                    },
                    Code = reply.Ack.Code ?? reply.Ack.Outcome,
                    MessageUuid = reply.Ack.ChatMessageUuid ?? messageUuid,
                    RoomSeq = reply.Ack.RoomSeq,
                    MessageStateSeq = reply.Ack.MessageStateSeq
                };
            }

            return new ChatCommandResultModel
            {
                Status = reply.ErrorCode switch
                {
                    ErrorCodes.MessageStateConflict => ChatCommandStatus.Conflict,
                    "disconnected" => ChatCommandStatus.NotConnected,
                    _ => ChatCommandStatus.Refused
                },
                Code = reply.ErrorCode,
                MessageUuid = messageUuid
            };
        }
        finally
        {
            _operations.TryRemove(frame.ChatOperationUuid, out _);
        }
    }

    // Send an operation, or a query asking what became of it, when its turn comes
    private async Task<SendOutcome> SendOperationAsync(PendingOperation operation, bool query, DateTime deadline, CancellationToken ct)
    {
        // Leave room for the answer to make it back before the deadline
        var sendBy = deadline - TimeSpan.FromSeconds(1);
        if (!await _operationPacer.WaitAsync(sendBy, ct)) return SendOutcome.RateLimited;
        // The answer may have turned up while this was waiting for its turn
        if (operation.Reply != null) return SendOutcome.Sent;
        operation.AwaitingQuery = query;
        object frame = query ? new QueryOperationFrame { ChatOperationUuid = operation.Frame.ChatOperationUuid } : operation.Frame;
        return await SendFrameAsync(frame, ct) ? SendOutcome.Sent : SendOutcome.NotConnected;
    }

    // What the host has to say about an operation next. Null if it says nothing for the whole of the timeout
    private static async Task<string?> NextOperationSignalAsync(PendingOperation operation, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await operation.Signals.Reader.ReadAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static ChatCommandResultModel OperationNotSent(SendOutcome outcome, string? messageUuid)
    {
        return outcome == SendOutcome.RateLimited
            ? new ChatCommandResultModel { Status = ChatCommandStatus.RateLimited, MessageUuid = messageUuid, Code = ErrorCodes.RateLimited }
            : new ChatCommandResultModel { Status = ChatCommandStatus.NotConnected, MessageUuid = messageUuid };
    }

    private static ChatCommandResultModel OperationGaveUp(bool turnedAway, string? messageUuid)
    {
        // Turned away is a definite no. Anything else and it might have been applied without us hearing about it
        return turnedAway
            ? new ChatCommandResultModel { Status = ChatCommandStatus.RateLimited, MessageUuid = messageUuid, Code = ErrorCodes.RateLimited }
            : new ChatCommandResultModel { Status = ChatCommandStatus.TimedOut, MessageUuid = messageUuid };
    }

    private enum SendOutcome
    {
        Sent,
        // Not connected, link frozen or the frame is too big
        NotConnected,
        // Its turn to be sent wouldn't have come round in time
        RateLimited
    }

    /// <summary>
    /// Send a post or a reaction when its turn comes round. Operations have a queue of their own, see
    /// <see cref="SendOperationAsync"/>
    /// </summary>
    /// <param name="frame">Frame to send</param>
    /// <param name="deadline">Give up if its turn hasn't come by then, which only happens while backing off from a rate limit</param>
    /// <param name="ct">Cancellation token</param>
    private async Task<SendOutcome> SendPacedAsync(object frame, DateTime deadline, CancellationToken ct)
    {
        if (_connection is not { Welcomed: true }) return SendOutcome.NotConnected;
        if (!await _postPacer.WaitAsync(deadline, ct))
        {
            _logger.Error($"Not sending {frame.GetType().Name} as the chat host is rate limiting us and its turn wouldn't come for more than {_config.CommandTimeout.TotalSeconds:N0} seconds");
            return SendOutcome.RateLimited;
        }

        return await SendFrameAsync(frame, ct) ? SendOutcome.Sent : SendOutcome.NotConnected;
    }

    private async Task<bool> SendFrameAsync(object frame, CancellationToken ct = default)
    {
        var connection = _connection;
        if (connection is not { Welcomed: true } || connection.Socket.State != WebSocketStateOpen)
        {
            _logger.Debug($"Can't send {frame.GetType().Name} as the chat isn't connected");
            return false;
        }

        // The host only takes these while the link to the forum is frozen
        if (LinkState == "frozen" && frame is not (JoinFrame or QueryOperationFrame or PingFrame or StreamWatchFrame))
        {
            _logger.Info($"Not sending {frame.GetType().Name} as the chat is frozen");
            return false;
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(frame, frame.GetType(), JsonOptions);
        if (payload.Length > MaxFrameBytes)
        {
            _logger.Error($"Refusing to send {frame.GetType().Name} as it's {payload.Length} bytes and the limit is {MaxFrameBytes}");
            return false;
        }

        if (_logger.IsTraceEnabled) _logger.Trace($"=> {Encoding.UTF8.GetString(payload)}");
        try
        {
            // ClientWebSocket only tolerates one send at a time
            await _sendLock.WaitAsync(ct);
            try
            {
                await connection.Socket.SendAsync(payload.AsMemory(), System.Net.WebSockets.WebSocketMessageType.Text, true, ct);
            }
            finally
            {
                _sendLock.Release();
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            _logger.Error($"Failed to send {frame.GetType().Name}");
            _logger.Error(e);
            return false;
        }
    }

    private const System.Net.WebSockets.WebSocketState WebSocketStateOpen = System.Net.WebSockets.WebSocketState.Open;

    #endregion

    #region REST

    /// <summary>
    /// Fetch a message from the chat host. Mostly useful for the state sequence of something that was posted before
    /// this client was around
    /// </summary>
    /// <returns>Null if the host has no such message (or we're not allowed to see it)</returns>
    public async Task<ChatRowModel?> GetMessageAsync(string messageUuid, CancellationToken ct = default)
    {
        using var response = await GetJsonAsync(ApiUri($"messages/{Uri.EscapeDataString(messageUuid)}"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!document.RootElement.TryGetProperty("html", out var html) || html.ValueKind != JsonValueKind.String) return null;
        var row = ChatRowParser.Parse(html.GetString());
        if (row != null) _messageStates.Update(row.MessageUuid ?? messageUuid, row.MessageStateSeq);
        return row;
    }

    /// <summary>
    /// List the rooms the host has along with their newest sequence. Handy for finding out what a room's UUID is
    /// </summary>
    /// <param name="kind">listed for the public rooms</param>
    /// <param name="ct">Cancellation token</param>
    public async Task<List<ChatRoomHeadModel>> GetRoomHeadsAsync(string kind = "listed", CancellationToken ct = default)
    {
        using var response = await GetJsonAsync(ApiUri($"rooms/heads?kind={Uri.EscapeDataString(kind)}"), ct);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var rooms = new List<ChatRoomHeadModel>();
        if (!document.RootElement.TryGetProperty("rooms", out var list) || list.ValueKind != JsonValueKind.Array) return rooms;
        foreach (var room in list.EnumerateArray())
        {
            if (room.ValueKind != JsonValueKind.Object || !room.TryGetProperty("chat_room_uuid", out var uuid) ||
                uuid.ValueKind != JsonValueKind.String) continue;
            rooms.Add(new ChatRoomHeadModel
            {
                RoomUuid = uuid.GetString()!,
                HeadSeq = room.TryGetProperty("head_seq", out var head) && head.ValueKind == JsonValueKind.Number && head.TryGetInt64(out var seq) ? seq : null,
                RawJson = room.GetRawText()
            });
        }

        return rooms;
    }

    // GET something off the chat host's REST API, solving the challenge in front of it if there is one
    private async Task<HttpResponseMessage> GetJsonAsync(Uri uri, CancellationToken ct)
    {
        var response = await SendPastChallengeAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("application/json");
            return request;
        }, ct);
        if (!await EphyraChallenge.IsChallengeAsync(response, ct)) return response;
        // HttpClient counts a 203 as success, but what came back is a challenge page and not what was asked for
        var status = response.StatusCode;
        response.Dispose();
        throw new HttpRequestException($"Chat host is behind a challenge ({(int)status}) which couldn't be solved", null, status);
    }

    /// <summary>
    /// List the side rooms (direct chats and groups) we're a member of, most recently active first. This is the
    /// only way to learn about ones that had something posted in them while we weren't connected: compare each
    /// room's LastMessageSeq with its ReadSeq
    /// </summary>
    /// <param name="limit">How many to a page, 1 to 100</param>
    /// <param name="cursor">NextCursor of the page before, null for the first page</param>
    /// <param name="ct">Cancellation token</param>
    public async Task<ChatSideRoomPageModel> GetSideRoomsAsync(int limit = 20, string? cursor = null, CancellationToken ct = default)
    {
        var path = $"side_rooms?limit={Math.Clamp(limit, 1, 100)}";
        if (!string.IsNullOrEmpty(cursor)) path += $"&cursor={Uri.EscapeDataString(cursor)}";
        using var response = await GetJsonAsync(ApiUri(path), ct);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var page = new ChatSideRoomPageModel();
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return page;
        if (root.TryGetProperty("rooms", out var rooms) && rooms.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in rooms.EnumerateArray())
            {
                if (ParseSideRoom(item) is { } room) page.Rooms.Add(room);
            }
        }

        if (root.TryGetProperty("page", out var paging) && paging.ValueKind == JsonValueKind.Object &&
            paging.TryGetProperty("next_cursor", out var next) && next.ValueKind == JsonValueKind.String)
        {
            page.NextCursor = string.IsNullOrEmpty(next.GetString()) ? null : next.GetString();
        }

        return page;
    }

    /// <summary>
    /// Ask the host about one side room: what sort it is, who's in it and where its newest message and our read
    /// position are. Doesn't need the room to be subscribed
    /// </summary>
    /// <returns>Null if there's no such side room or we're not in it</returns>
    public async Task<ChatSideRoomModel?> GetSideRoomAsync(string roomUuid, CancellationToken ct = default)
    {
        using var response = await GetJsonAsync(ApiUri($"side_rooms/{Uri.EscapeDataString(roomUuid)}"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        // The web client reads the answer as the row itself. Allow for it being wrapped, it costs nothing
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("chat_room_uuid", out _) &&
            root.TryGetProperty("room", out var wrapped))
        {
            root = wrapped;
        }

        return ParseSideRoom(root);
    }

    private static ChatSideRoomModel? ParseSideRoom(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("chat_room_uuid", out var uuid) ||
            uuid.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(uuid.GetString()))
        {
            return null;
        }

        string? Text(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
        long? Sequence(string name) =>
            row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var seq) && seq >= 0 ? seq : null;

        var kind = Text(row, "side_room_kind") == "group" ? ChatSideRoomKind.Group : ChatSideRoomKind.Direct;
        var members = new List<ChatSideRoomMemberModel>();
        if (row.TryGetProperty("members", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var member = BuildMember(Text(item, "principal_uuid"), Text(item, "display_name"), Text(item, "avatar_url"),
                    item.TryGetProperty("added_at", out var added) ? ToTimestamp(added) : null);
                if (member != null) members.Add(member);
            }
        }

        return new ChatSideRoomModel
        {
            RoomUuid = uuid.GetString()!,
            Kind = kind,
            Title = kind == ChatSideRoomKind.Group ? Text(row, "title") : null,
            OwnerPrincipalUuid = kind == ChatSideRoomKind.Group ? Text(row, "owner_principal_uuid") : null,
            Slug = Text(row, "slug"),
            Members = members,
            LastMessageSeq = Sequence("last_message_seq"),
            ReadSeq = Sequence("read_seq"),
            RawJson = row.GetRawText()
        };
    }

    /// <summary>
    /// Ask the forum who a principal is using this client's cookies. Only works if the forum cookies are in the jar and
    /// nothing is standing in front of the forum, otherwise do it through your own <see cref="EphyraForumClient"/>
    /// </summary>
    public Task<ChatWhoisModel?> WhoisAsync(string principalUuid, CancellationToken ct = default)
    {
        return new EphyraForumClient(Http(), _config.ForumBaseUri) { WhoisPath = _config.WhoisPath }.WhoisAsync(principalUuid, ct);
    }

    #endregion
}
