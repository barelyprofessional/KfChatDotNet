using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using EphyraChatClient.Internal;
using EphyraChatClient.Models;
using EphyraChatClient.Models.Events;
using EphyraChatClient.Models.Wire;
using NLog;
// It's a fucking lie. You must use conditional access or you WILL get NullReferenceErrors if an event is not in use
// ReSharper disable ConditionalAccessQualifierIsNonNullableAccordingToAPIContract

namespace EphyraChatClient;

/// <summary>
/// Client for Ephyra-Chat, the thing that replaced Sneedchat.
///
/// Unlike the old ChatClient this looks after itself: it reconnects with backoff, gets itself a fresh session from the
/// forum when the chat host stops accepting the cookie, pings, rejoins rooms from where it left off and keeps track of
/// the state edits and deletes need. You tell it which rooms you want, start it and listen to the events.
/// </summary>
public partial class EphyraClient : IAsyncDisposable
{
    public const string SubProtocol = "ephyra-chat.v1";
    public const string SessionCookieName = "ephyra_chat_session";
    /// <summary>Largest frame (as UTF-8 encoded JSON) the chat host will take</summary>
    public const int MaxFrameBytes = 16 * 1024;
    // What KiwiFlare / Tartarus answers a GET (the upgrade included) with when it wants a challenge solved before
    // it'll pass anything on. Anything with a body gets a 401 instead, see EphyraChallenge
    private const int ChallengeStatusCode = EphyraChallenge.ChallengePageStatusCode;
    // How long the web client gives the host to answer an open_side_room
    private static readonly TimeSpan SideRoomOpenTimeout = TimeSpan.FromSeconds(30);
    private const string SideRoomKindName = "side";
    // Close code the web client uses when the host stops answering pings
    private const int PongTimeoutCloseCode = 4008;
    // What a 4010 close says when it's for racking up errors and not for something we aren't allowed to do
    private const string ProtocolErrorsCloseDescription = "protocol_errors";

    public event EventHandlers.OnConnectedEventHandler? OnConnected;
    public event EventHandlers.OnDisconnectedEventHandler? OnDisconnected;
    public event EventHandlers.OnSessionEstablishedEventHandler? OnSessionEstablished;
    public event EventHandlers.OnAdmissionFailedEventHandler? OnAdmissionFailed;
    public event EventHandlers.OnLinkStateChangedEventHandler? OnLinkStateChanged;
    public event EventHandlers.OnRoomJoinedEventHandler? OnRoomJoined;
    public event EventHandlers.OnRoomJoinFailedEventHandler? OnRoomJoinFailed;
    public event EventHandlers.OnRoomLeftEventHandler? OnRoomLeft;
    public event EventHandlers.OnPresenceEventHandler? OnPresence;
    public event EventHandlers.OnUsersJoinedEventHandler? OnUsersJoined;
    public event EventHandlers.OnUsersPartedEventHandler? OnUsersParted;
    public event EventHandlers.OnMessageEventHandler? OnMessagePosted;
    public event EventHandlers.OnMessageEventHandler? OnMessageRevised;
    public event EventHandlers.OnMessageEventHandler? OnMessageRestored;
    public event EventHandlers.OnMessageDeletedEventHandler? OnMessageDeleted;
    public event EventHandlers.OnReactionEventHandler? OnReaction;
    public event EventHandlers.OnSubtitleChangedEventHandler? OnSubtitleChanged;
    public event EventHandlers.OnMotdChangedEventHandler? OnMotdChanged;
    public event EventHandlers.OnStreamChangedEventHandler? OnStreamChanged;
    public event EventHandlers.OnSanctionEventHandler? OnSanction;
    public event EventHandlers.OnSideRoomChangedEventHandler? OnSideRoomChanged;
    public event EventHandlers.OnSideRoomEventEventHandler? OnSideRoomEvent;
    public event EventHandlers.OnPrincipalChangedEventHandler? OnPrincipalChanged;
    public event EventHandlers.OnEntryEventHandler? OnEntry;
    public event EventHandlers.OnErrorEventHandler? OnError;
    public event EventHandlers.OnUnknownFrameEventHandler? OnUnknownFrame;

    /// <summary>When anything at all was last received from the chat host (pongs included)</summary>
    public DateTime LastPacketReceived = DateTime.UtcNow;
    /// <summary>
    /// How long ago the event that's being handled right now came in, zero when the handlers are caught up.
    /// Events are handed out one at a time, so if this keeps growing a handler is stuck and nothing behind it is being
    /// delivered (messages included), even though the connection itself still looks perfectly healthy
    /// </summary>
    public TimeSpan EventBacklogAge
    {
        get
        {
            var since = Interlocked.Read(ref _dispatchingSince);
            return since == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Max(0, DateTime.UtcNow.Ticks - since));
        }
    }
    /// <summary>Who the chat host says we are. Null until the first welcome</summary>
    public string? PrincipalUuid { get; private set; }
    public string? DisplayName { get; private set; }
    /// <summary>
    /// linked, headless or frozen. While frozen the host only accepts joins and pings, nothing can be posted
    /// </summary>
    public string LinkState { get; private set; } = "linked";
    /// <summary>
    /// The room that's home, from <see cref="EphyraClientConfigModel.MainRoomUuid"/>. For when something that happened
    /// in a side room needs announcing where everybody can see it. Null if there isn't one
    /// </summary>
    public string? MainRoomUuid => _config.MainRoomUuid;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        // Don't mangle emoji and friends into \u escapes, it just wastes the frame budget
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private EphyraClientConfigModel _config;
    private CookieContainer _cookies = new();
    private HttpClient? _httpClient;
    private readonly Lock _httpLock = new();

    private readonly Lock _lifecycleLock = new();
    private Task? _runTask;
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _delayCts;
    private int _forceReconnect;
    private readonly SemaphoreSlim _challengeLock = new(1, 1);
    // Goes up every time a challenge gets solved
    private int _challengeGeneration;
    private volatile bool _halted;
    private volatile Connection? _connection;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private readonly Lock _stateLock = new();
    private readonly Dictionary<string, RoomState> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ChatPrincipalModel> _directory = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PendingOperation> _operations = new(StringComparer.OrdinalIgnoreCase);
    private readonly MessageStateCache _messageStates = new();
    private readonly KeyedLock _messageLocks = new();
    // Message UUID -> number of the newest edit/delete/restore asked for. An edit that finds a higher number than its
    // own when its turn comes has been overtaken and doesn't need sending
    private readonly ConcurrentDictionary<string, long> _latestChange = new(StringComparer.OrdinalIgnoreCase);
    // The answer to an open_side_room doesn't say which request it's answering, so only one is ever in flight
    private readonly SemaphoreSlim _sideRoomOpenLock = new(1, 1);
    private volatile PendingSideRoomOpen? _pendingSideRoomOpen;
    // Room UUID -> when a read position may next be sent for it and the highest one that's been asked for
    private readonly Dictionary<string, ReadPosition> _readPositions = new(StringComparer.OrdinalIgnoreCase);
    // The host limits posting and changing messages separately (it carries on taking posts while it's refusing
    // edits), so they're paced separately too. Otherwise a game that edits too fast would stop the bot from talking
    private readonly CommandPacer _postPacer;
    private readonly CommandPacer _operationPacer;

    private readonly Channel<(Action Handler, long QueuedTicks)> _events =
        Channel.CreateUnbounded<(Action Handler, long QueuedTicks)>(new UnboundedChannelOptions { SingleReader = true });
    // When the event that's being handled right now was queued, 0 if nothing is being handled
    private long _dispatchingSince;

    private class Connection(ClientWebSocket socket, CancellationTokenSource cts)
    {
        public readonly ClientWebSocket Socket = socket;
        public readonly CancellationTokenSource Cts = cts;
        public volatile bool Welcomed;
        public DateTime WelcomedAt;
        // When anything at all last came in on this socket
        public long LastFrameTicks;
        // Set when we're the ones who killed it, so the disconnect can be reported with the right code
        public int? LocalCloseCode;
        public string? LocalCloseDescription;
    }

    private class ConnectionEnd
    {
        public bool Connected;
        public bool Welcomed;
        public TimeSpan WelcomedFor;
        public int? CloseCode;
        public string? CloseDescription;
        public int? UpgradeStatus;
        public Exception? Exception;
    }

    private class RoomState(string uuid)
    {
        public readonly string Uuid = uuid;
        // We want to be in this room and will keep (re)joining it
        public bool Desired;
        public bool Joined;
        // A join has been sent and not answered yet
        public bool Joining;
        public bool JoinSentWithCursor;
        public int JoinFailures;
        public string? Kind;
        // Sequence of the last entry we've seen. Null means we don't know where we are and the next join is a fresh one
        public long? LastSeq;
        // Entries at or below this arrived as part of a join's replay rather than live
        public long? ReplayThrough;
        public bool ReplayIsHistory;
        public Dictionary<string, ChatPrincipalModel> Presence = new(StringComparer.OrdinalIgnoreCase);
        // The pinned message, null if there isn't one
        public ChatMotdModel? Motd;
        // The featured stream, null if there isn't one. Shares its spot with the pinned message
        public ChatStreamModel? Stream;
        public int WatchingGuests;
        // What sort of side room it is and who's in it, null for listed rooms. Replaced wholesale whenever it
        // changes and never modified, as event handlers are handed the same object
        public ChatSideRoomModel? SideRoom;
        // When something was last received from or sent to the room. Only looked at for side rooms
        public DateTime LastActivity = DateTime.UtcNow;
        // What side_room_changed last said the newest message is, for when that arrives before we know the room
        public long? AnnouncedLastMessageSeq;
        // Completed when the room is joined (null) or definitely isn't going to be (the reason)
        public List<TaskCompletionSource<string?>>? JoinWaiters;

        public bool IsSide => SideRoom != null || Kind == SideRoomKindName;
    }

    private class PendingSideRoomOpen(List<string> principals)
    {
        public readonly List<string> Principals = principals;
        public readonly TaskCompletionSource<(ChatSideRoomModel? Room, string? Code)> Answer =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private class ReadPosition
    {
        public long Sent;
        public long Wanted;
        public DateTime NextSend = DateTime.MinValue;
        public bool Scheduled;
    }

    private class PendingOperation(IOperationFrame frame)
    {
        // Signal that the operation is finished one way or the other and Reply has the answer
        public const string Completed = "completed";

        public readonly IOperationFrame Frame = frame;
        // Things the host said about the operation which the one waiting on it has to act on. Error codes, or Completed
        public readonly Channel<string> Signals = Channel.CreateUnbounded<string>();
        // Whether the last thing sent about the operation was a query_operation as opposed to the operation itself.
        // An error means something different depending on which of the two it's answering
        public volatile bool AwaitingQuery;
        private OperationReply? _reply;

        public OperationReply? Reply => Volatile.Read(ref _reply);

        public void Complete(OperationReply reply)
        {
            if (Interlocked.CompareExchange(ref _reply, reply, null) == null) Signals.Writer.TryWrite(Completed);
        }
    }

    private record OperationReply(CommandAckFrame? Ack, string? ErrorCode);

    public EphyraClient(EphyraClientConfigModel config)
    {
        _config = config;
        _postPacer = new CommandPacer(config.MinCommandInterval, config.MaxCommandInterval);
        _operationPacer = new CommandPacer(config.MinCommandInterval, config.MaxCommandInterval);
        LoadCookies(config.Cookies);
        if (!string.IsNullOrEmpty(config.MainRoomUuid))
        {
            lock (_stateLock)
            {
                GetRoom(config.MainRoomUuid).Desired = true;
            }
        }

        _ = Task.Run(DispatchEventsAsync);
    }

    #region Configuration and cookies

    /// <summary>
    /// Swap the config out. Takes effect from the next connection attempt
    /// </summary>
    public void UpdateConfig(EphyraClientConfigModel config)
    {
        _config = config;
        LoadCookies(config.Cookies);
        lock (_httpLock)
        {
            // Proxy might have changed and that can't be altered on a handler that's been used
            _httpClient?.Dispose();
            _httpClient = null;
        }
    }

    /// <summary>
    /// Add or replace cookies. Anything already in the jar which isn't in the dictionary is left alone, so the
    /// chat session survives you refreshing the forum cookies
    /// </summary>
    public void UpdateCookies(Dictionary<string, string> cookies)
    {
        LoadCookies(cookies);
    }

    /// <summary>
    /// Everything in the cookie jar, including the chat session cookie if we've been issued one
    /// </summary>
    public Dictionary<string, string> GetCookies()
    {
        var cookies = new Dictionary<string, string>();
        foreach (Cookie cookie in _cookies.GetAllCookies())
        {
            if (cookie.Expired) continue;
            cookies[cookie.Name] = cookie.Value;
        }

        return cookies;
    }

    /// <summary>
    /// Throw away the chat session cookie so the next connection has to get a new one from the forum
    /// </summary>
    public void ForgetSession()
    {
        foreach (Cookie cookie in _cookies.GetAllCookies())
        {
            if (cookie.Name == SessionCookieName) cookie.Expired = true;
        }
    }

    private void LoadCookies(Dictionary<string, string> cookies)
    {
        var domain = _config.CookieDomain ?? _config.ForumBaseUri.Host;
        foreach (var (name, value) in cookies)
        {
            try
            {
                _cookies.Add(new Cookie(name, value, "/", domain));
            }
            catch (CookieException e)
            {
                _logger.Error($"Couldn't add cookie '{name}' to the jar");
                _logger.Error(e);
            }
        }
    }

    private Uri ApiUri(string path)
    {
        var builder = new UriBuilder(_config.ChatEndpoint);
        var query = string.Empty;
        var queryStart = path.IndexOf('?');
        if (queryStart >= 0)
        {
            query = path[(queryStart + 1)..];
            path = path[..queryStart];
        }
        builder.Path = $"{builder.Path.TrimEnd('/')}/v1/{path}";
        builder.Query = query;
        return builder.Uri;
    }

    private Uri ConnectUri()
    {
        var builder = new UriBuilder(ApiUri("connect"));
        builder.Scheme = builder.Scheme == "https" ? "wss" : "ws";
        return builder.Uri;
    }

    private string? Origin()
    {
        if (_config.Origin != null) return _config.Origin.Length == 0 ? null : _config.Origin;
        return _config.ForumBaseUri.GetLeftPart(UriPartial.Authority);
    }

    private HttpClient Http()
    {
        lock (_httpLock)
        {
            if (_httpClient != null) return _httpClient;
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                CookieContainer = _cookies,
                UseCookies = true
            };
            if (_config.Proxy != null)
            {
                handler.Proxy = new WebProxy(_config.Proxy);
                handler.UseProxy = true;
            }

            _httpClient = new HttpClient(handler) { Timeout = _config.HttpTimeout };
            if (_config.UserAgent != null) _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(_config.UserAgent);
            return _httpClient;
        }
    }

    #endregion

    #region Lifecycle

    /// <summary>
    /// Start connecting. Returns straight away, wait for OnConnected / OnRoomJoined to know when it's usable.
    /// From here on the client keeps itself connected until you stop it or the host tells it to go away for good
    /// </summary>
    public Task StartAsync()
    {
        lock (_lifecycleLock)
        {
            if (_runTask is { IsCompleted: false }) return Task.CompletedTask;
            _halted = false;
            _runCts = new CancellationTokenSource();
            var ct = _runCts.Token;
            _runTask = Task.Run(() => RunAsync(ct), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Close the connection and stay disconnected until StartAsync is called again
    /// </summary>
    public async Task StopAsync()
    {
        Task? run;
        lock (_lifecycleLock)
        {
            run = _runTask;
            try
            {
                _runCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already stopped
            }
        }

        var connection = _connection;
        if (connection != null) await CloseConnectionAsync(connection, (int)WebSocketCloseStatus.NormalClosure, "Closing websocket");
        if (run != null)
        {
            try
            {
                await run;
            }
            catch (Exception e)
            {
                _logger.Error("Connection loop blew up while stopping");
                _logger.Error(e);
            }
        }
    }

    /// <summary>
    /// Same as StopAsync, kept so there's something synchronous to call
    /// </summary>
    public void Disconnect()
    {
        StopAsync().Wait();
    }

    public Task DisconnectAsync() => StopAsync();

    /// <summary>
    /// Drop whatever connection there is and connect again right now, skipping any backoff that's in progress.
    /// Also restarts a client which had given up or was never started
    /// </summary>
    public async Task ReconnectAsync()
    {
        bool running;
        lock (_lifecycleLock)
        {
            running = _runTask is { IsCompleted: false };
        }

        if (!running)
        {
            await StartAsync();
            return;
        }

        Interlocked.Exchange(ref _forceReconnect, 1);
        var connection = _connection;
        if (connection != null)
        {
            connection.LocalCloseDescription = "Reconnect requested";
            connection.Socket.Abort();
        }

        try
        {
            _delayCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The delay finished by itself in the meantime
        }
    }

    /// <summary>
    /// True once the socket is open and the host has welcomed us. You still need to be in a room to post to it
    /// </summary>
    public bool IsConnected()
    {
        var connection = _connection;
        return connection is { Welcomed: true } && connection.Socket.State == WebSocketState.Open;
    }

    /// <summary>
    /// True if the client gave up for good (banned, not permitted). ReconnectAsync gets it going again
    /// </summary>
    public bool IsHalted() => _halted;

    public bool IsJoined(string roomUuid)
    {
        if (!IsConnected()) return false;
        lock (_stateLock)
        {
            return _rooms.TryGetValue(roomUuid, out var room) && room.Joined;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _events.Writer.TryComplete();
        lock (_httpLock)
        {
            _httpClient?.Dispose();
            _httpClient = null;
        }
        GC.SuppressFinalize(this);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var attempts = 0;
        var admissionTried = false;
        var challengeTried = false;
        var staleRetries = 0;
        var protocolErrorKicks = 0;
        var readmittedAfter4003 = false;
        while (!ct.IsCancellationRequested)
        {
            var end = await RunConnectionAsync(ct);
            if (end.Welcomed)
            {
                attempts = 0;
                admissionTried = false;
                // Same idea as the web client: a connection that held for a while earns its retries back
                if (end.WelcomedFor > TimeSpan.FromMinutes(2))
                {
                    staleRetries = 0;
                    readmittedAfter4003 = false;
                }

                if (end.WelcomedFor > TimeSpan.FromMinutes(10)) protocolErrorKicks = 0;
            }

            var forced = Interlocked.Exchange(ref _forceReconnect, 0) == 1;
            string? haltReason = null;
            var delay = TimeSpan.Zero;
            var considerAdmission = false;
            if (ct.IsCancellationRequested)
            {
                haltReason = "stopped";
            }
            else if (forced)
            {
                admissionTried = false;
                considerAdmission = end.UpgradeStatus is 401 or 403;
            }
            else switch (end.CloseCode)
            {
                case 4004:
                    haltReason = "banned";
                    break;
                case 4010 when end.CloseDescription == ProtocolErrorsCloseDescription && protocolErrorKicks < 3:
                    // Not a ban. The host hangs up when a connection racks up too many errors, which is what happens
                    // if it rate limits us and we keep at it. The web client gives up here as it's got a person to
                    // reload the page. We sit it out, come back and go a lot easier on it
                    protocolErrorKicks++;
                    admissionTried = false;
                    delay = TimeSpan.FromSeconds(30 * Math.Pow(2, protocolErrorKicks - 1) + Random.Shared.NextDouble() * 10);
                    _postPacer.RateLimited();
                    _operationPacer.RateLimited();
                    _logger.Error($"Chat host hung up on us for causing too many errors ({protocolErrorKicks} time(s) in a row now)");
                    break;
                case 4010:
                    haltReason = "not_permitted";
                    break;
                case 4009 when staleRetries > 0:
                    haltReason = "not_permitted";
                    break;
                case 4009:
                    // Web client waits it out for a good while and gives it exactly one more go
                    staleRetries = 1;
                    admissionTried = false;
                    delay = TimeSpan.FromSeconds(80 + Random.Shared.NextDouble() * 15);
                    break;
                case 4003 when readmittedAfter4003:
                    haltReason = "not_permitted";
                    break;
                default:
                    considerAdmission = true;
                    break;
            }

            Raise(() => OnDisconnected?.Invoke(this, new ChatDisconnectedModel
            {
                WasConnected = end.Connected,
                WasWelcomed = end.Welcomed,
                CloseCode = end.CloseCode,
                CloseDescription = end.CloseDescription,
                UpgradeStatusCode = end.UpgradeStatus,
                Exception = end.Exception,
                WillReconnect = haltReason == null,
                HaltReason = haltReason
            }));

            if (haltReason != null)
            {
                if (haltReason != "stopped")
                {
                    _logger.Error($"Chat host closed the connection with {end.CloseCode} ({haltReason}). Giving up until told to reconnect");
                    _halted = true;
                }
                return;
            }

            // A 203 to the upgrade never reached the chat host. It's the challenge in front of it wanting solving
            if (end is { Connected: false, UpgradeStatus: ChallengeStatusCode })
            {
                considerAdmission = false;
                if (!challengeTried && await SolveChallengeAsync(ct))
                {
                    // Straight back in with the clearance. Same latch idea as below: if that still gets a 203 it's
                    // the backoff next instead of solving challenges flat out
                    challengeTried = true;
                    continue;
                }

                challengeTried = false;
                delay = ReconnectDelay(attempts++);
            }
            else
            {
                challengeTried = false;
            }

            if (considerAdmission)
            {
                var sessionClose = end.CloseCode is 4001 or 4003;
                var refusedUpgrade = end.UpgradeStatus is 401 or 403;
                var needsTicket = sessionClose || refusedUpgrade;
                // Dropped before the welcome without being told why. Ask the host directly whether it's the session
                // (a refused upgrade already answered that, and if the socket never opened the host isn't there to ask)
                if (!needsTicket && end is { Connected: true, Welcomed: false } && !admissionTried)
                {
                    needsTicket = await SessionRefusedAsync(ct);
                }

                if (needsTicket && !admissionTried)
                {
                    admissionTried = true;
                    if (end.CloseCode == 4003) readmittedAfter4003 = true;
                    if (await AdmitAsync(ct))
                    {
                        // Straight back in with the new session. The latch stays set so a host which refuses the
                        // brand-new session as well sends us to the backoff instead of around in circles
                        continue;
                    }

                    admissionTried = false;
                    delay = ReconnectDelay(attempts++);
                }
                else if (!forced)
                {
                    admissionTried = false;
                    delay = ReconnectDelay(attempts++);
                }
            }

            if (delay > TimeSpan.Zero)
            {
                _logger.Info($"Reconnecting to chat in {delay.TotalSeconds:N1} seconds");
                await InterruptibleDelayAsync(delay, ct);
            }
        }
    }

    // Full jitter over a bounded exponential window: anywhere between 250ms and min(30s, 1s * 2^attempt)
    private static TimeSpan ReconnectDelay(int attempt)
    {
        var ceiling = Math.Min(30_000, 1000 * Math.Pow(2, Math.Clamp(attempt, 0, 5)));
        return TimeSpan.FromMilliseconds(250 + Random.Shared.NextDouble() * (ceiling - 250));
    }

    private async Task InterruptibleDelayAsync(TimeSpan delay, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _delayCts = cts;
        try
        {
            // ReconnectAsync may have been called between the connection ending and us getting here
            if (Volatile.Read(ref _forceReconnect) == 1) return;
            await Task.Delay(delay, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Either we're stopping or somebody wants the reconnect to happen now
        }
        finally
        {
            _delayCts = null;
        }
    }

    private async Task<ConnectionEnd> RunConnectionAsync(CancellationToken ct)
    {
        var end = new ConnectionEnd();
        var socket = new ClientWebSocket();
        var connection = new Connection(socket, CancellationTokenSource.CreateLinkedTokenSource(ct));
        try
        {
            socket.Options.AddSubProtocol(SubProtocol);
            socket.Options.Cookies = _cookies;
            socket.Options.CollectHttpResponseDetails = true;
            // The application level ping is what matters, this just keep overzealous routers from shitting all over it
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
            if (_config.Proxy != null) socket.Options.Proxy = new WebProxy(_config.Proxy);
            if (_config.UserAgent != null) socket.Options.SetRequestHeader("User-Agent", _config.UserAgent);
            var origin = Origin();
            if (origin != null) socket.Options.SetRequestHeader("Origin", origin);

            _connection = connection;
            var uri = ConnectUri();
            _logger.Debug($"Connecting to {uri}");
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(connection.Cts.Token))
            {
                connectCts.CancelAfter(_config.ConnectTimeout);
                await socket.ConnectAsync(uri, connectCts.Token);
            }

            end.Connected = true;
            _logger.Debug("Socket is open, waiting to be welcomed");
            await ReceiveLoopAsync(connection);
        }
        catch (Exception e)
        {
            end.Exception = e;
        }
        finally
        {
            if (!end.Connected) end.UpgradeStatus = UpgradeStatus(socket, end.Exception);
            end.CloseCode = connection.LocalCloseCode ?? (socket.CloseStatus == null ? null : (int)socket.CloseStatus);
            end.CloseDescription = connection.LocalCloseDescription ?? socket.CloseStatusDescription;
            end.Welcomed = connection.Welcomed;
            if (connection.Welcomed) end.WelcomedFor = DateTime.UtcNow - connection.WelcomedAt;
            _connection = null;
            try
            {
                await connection.Cts.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
                // Nothing left to cancel
            }
            ResetSessionState();
            socket.Dispose();
            connection.Cts.Dispose();
        }

        if (end.Exception is OperationCanceledException && ct.IsCancellationRequested)
        {
            _logger.Info("Chat connection closed as the client is stopping");
        }
        else
        {
            _logger.Error($"Chat connection ended (or never opened). Connected => {end.Connected}; Welcomed => {end.Welcomed}; " +
                          $"Upgrade Status => {end.UpgradeStatus}; Close Code => {end.CloseCode}; Close Description => {end.CloseDescription}");
            if (end.Exception != null) _logger.Error(end.Exception);
        }

        return end;
    }

    private static int? UpgradeStatus(ClientWebSocket socket, Exception? exception)
    {
        try
        {
            if ((int)socket.HttpStatusCode != 0) return (int)socket.HttpStatusCode;
        }
        catch (Exception)
        {
            // Depending on how far the handshake got this isn't always readable
        }

        // "The server returned status code '401' when status code '101' was expected."
        for (var e = exception; e != null; e = e.InnerException)
        {
            var match = StatusCodeRegex().Match(e.Message);
            if (match.Success) return int.Parse(match.Groups[1].Value);
        }

        return null;
    }

    [GeneratedRegex(@"status code '(\d{3})'")]
    private static partial Regex StatusCodeRegex();

    private async Task ReceiveLoopAsync(Connection connection)
    {
        var socket = connection.Socket;
        var ct = connection.Cts.Token;
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            message.SetLength(0);
            ValueWebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _logger.Info($"Chat host closed the socket: {(int?)socket.CloseStatus} {socket.CloseStatusDescription}");
                    try
                    {
                        using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closeCts.Token);
                    }
                    catch (Exception e)
                    {
                        _logger.Debug(e, "Failed to complete the close handshake, not that it matters");
                    }

                    return;
                }

                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            LastPacketReceived = DateTime.UtcNow;
            Interlocked.Exchange(ref connection.LastFrameTicks, LastPacketReceived.Ticks);
            if (result.MessageType != WebSocketMessageType.Text) continue;
            try
            {
                HandleFrame(connection, new ReadOnlyMemory<byte>(message.GetBuffer(), 0, (int)message.Length));
            }
            catch (Exception e)
            {
                // One frame we can't make sense of shouldn't take the connection down with it
                _logger.Error("Failed to handle a frame from the chat host");
                _logger.Error(e);
                _logger.Error($"Frame contents: {Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length)}");
            }
        }
    }

    private async Task PingLoopAsync(Connection connection)
    {
        var ct = connection.Cts.Token;
        try
        {
            using var timer = new PeriodicTimer(_config.PingInterval);
            while (await timer.WaitForNextTickAsync(ct))
            {
                var sentAt = DateTime.UtcNow.Ticks;
                // While frozen etc. the ping still goes out. If it can't be sent at all the receive loop will notice soon enough
                if (!await SendFrameAsync(new PingFrame(), ct)) continue;
                await Task.Delay(_config.PongTimeout, ct);
                // Anything that came in since counts as an answer, same as the web client. The pong itself can be
                // stuck behind a big replay, and a socket that's still delivering frames isn't dead
                if (Interlocked.Read(ref connection.LastFrameTicks) >= sentAt) continue;
                _logger.Error($"Nothing from the chat host within {_config.PongTimeout.TotalSeconds:N0} seconds of a ping, dropping the connection");
                connection.LocalCloseCode = PongTimeoutCloseCode;
                connection.LocalCloseDescription = "Pong timeout";
                connection.Socket.Abort();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Connection went away
        }
        catch (Exception e)
        {
            _logger.Error("Ping loop died");
            _logger.Error(e);
        }
    }

    private async Task CloseConnectionAsync(Connection connection, int code, string description)
    {
        connection.LocalCloseCode = code;
        connection.LocalCloseDescription = description;
        try
        {
            if (connection.Socket.State == WebSocketState.Open)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await connection.Socket.CloseOutputAsync((WebSocketCloseStatus)code, description, cts.Token);
            }
        }
        catch (Exception e)
        {
            _logger.Debug(e, "Polite close failed, aborting instead");
        }

        connection.Socket.Abort();
    }

    // Everything that's only true for the lifetime of one socket
    private void ResetSessionState()
    {
        lock (_stateLock)
        {
            foreach (var room in _rooms.Values)
            {
                room.Joined = false;
                room.Joining = false;
                room.ReplayThrough = null;
                room.Presence = new Dictionary<string, ChatPrincipalModel>(StringComparer.OrdinalIgnoreCase);
                room.WatchingGuests = 0;
                // A side room that isn't being kept joined only gets joined again when the host says somebody posted
                // in it, and it doesn't say so about anything posted while we were away. Going by the old cursor at
                // that point would drag in everything from the gap as if it had only just been said
                if (room.IsSide && !room.Desired) room.LastSeq = null;
            }
        }

        foreach (var operation in _operations.Values)
        {
            operation.Complete(new OperationReply(null, "disconnected"));
        }

        _pendingSideRoomOpen?.Answer.TrySetResult((null, "disconnected"));
    }

    #endregion

    #region Admission

    /// <summary>
    /// Whether the chat host itself says our session is no good (as opposed to it just being down)
    /// </summary>
    private async Task<bool> SessionRefusedAsync(CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ApiUri("sessions/current"));
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await Http().SendAsync(request, ct);
            // 404 is a chat host which predates the probe. 429 and 5xx are an outage and no reason to bother the forum
            return response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound;
        }
        catch (Exception e)
        {
            _logger.Debug(e, "Session probe failed, chat host is likely unreachable");
            return false;
        }
    }

    /// <summary>
    /// Get the challenge solver to solve whatever is standing in front of the chat host and put the cookies it comes
    /// back with in the jar
    /// </summary>
    /// <returns>True if there are new cookies to try again with</returns>
    private async Task<bool> SolveChallengeAsync(CancellationToken ct)
    {
        var solver = _config.ChallengeSolver;
        if (solver == null)
        {
            _logger.Error("There's a challenge to solve before the chat host can be reached, but no ChallengeSolver is configured");
            Raise(() => OnAdmissionFailed?.Invoke(this, new ChatAdmissionFailedModel
                { Failure = ChatAdmissionFailure.ChallengeFailed, StatusCode = ChallengeStatusCode }));
            return false;
        }

        var generation = Volatile.Read(ref _challengeGeneration);
        try
        {
            await _challengeLock.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        try
        {
            // Somebody else got a 203 at the same time and solved it while we were waiting, no need to do it twice
            if (Volatile.Read(ref _challengeGeneration) != generation) return true;
            _logger.Info("There's a challenge to solve before the chat host can be reached. Solving it");
            var cookies = await solver(ct);
            if (cookies.Count == 0)
            {
                _logger.Error("Challenge solver came back without any cookies");
                Raise(() => OnAdmissionFailed?.Invoke(this, new ChatAdmissionFailedModel
                    { Failure = ChatAdmissionFailure.ChallengeFailed, StatusCode = ChallengeStatusCode }));
                return false;
            }

            LoadCookies(cookies);
            Interlocked.Increment(ref _challengeGeneration);
            _logger.Info("Challenge solved");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception e)
        {
            _logger.Error("Caught an exception while trying to solve the challenge");
            _logger.Error(e);
            Raise(() => OnAdmissionFailed?.Invoke(this, new ChatAdmissionFailedModel
                { Failure = ChatAdmissionFailure.ChallengeFailed, StatusCode = ChallengeStatusCode, Exception = e }));
            return false;
        }
        finally
        {
            _challengeLock.Release();
        }
    }

    /// <summary>
    /// Send a request to the chat host. If it's answered with a challenge instead (a 203 for a GET, a 401 saying
    /// challenge_required for anything with a body), solve that and send it once more. A challenge can still come back
    /// from this if it couldn't be solved, callers must check with <see cref="EphyraChallenge.IsChallengeAsync"/>
    /// rather than take a 203 for success
    /// </summary>
    /// <param name="build">Builds the request. Called again for the second attempt as a request can't be sent twice</param>
    /// <param name="ct">Cancellation token</param>
    private async Task<HttpResponseMessage> SendPastChallengeAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        HttpResponseMessage response;
        using (var request = build())
        {
            response = await Http().SendAsync(request, ct);
        }

        if (!await EphyraChallenge.IsChallengeAsync(response, ct) || !await SolveChallengeAsync(ct)) return response;
        response.Dispose();
        using var retry = build();
        return await Http().SendAsync(retry, ct);
    }

    /// <summary>
    /// Get a ticket off the forum and swap it for a chat session cookie
    /// </summary>
    private async Task<bool> AdmitAsync(CancellationToken ct)
    {
        _logger.Info("Chat host doesn't accept our session, getting a new one");
        string ticket;
        try
        {
            if (_config.TicketProvider != null)
            {
                ticket = await _config.TicketProvider(ct);
            }
            else
            {
                var forum = new EphyraForumClient(Http(), _config.ForumBaseUri)
                {
                    TicketPath = _config.TicketPath, WhoisPath = _config.WhoisPath, CsrfField = _config.CsrfField
                };
                try
                {
                    ticket = await forum.RequestTicketAsync(await forum.GetCsrfTokenAsync(ct: ct), ct);
                }
                catch (EphyraTicketException e) when (e.Failure == ChatAdmissionFailure.ChallengeFailed && _config.ChallengeSolver != null)
                {
                    // The forum sits behind the same challenge as the chat host. One go at solving it, then it's a failure
                    if (!await SolveChallengeAsync(ct)) return false;
                    ticket = await forum.RequestTicketAsync(await forum.GetCsrfTokenAsync(ct: ct), ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (EphyraTicketException e)
        {
            _logger.Error("Forum didn't give us a ticket");
            _logger.Error(e);
            Raise(() => OnAdmissionFailed?.Invoke(this, new ChatAdmissionFailedModel
                { Failure = e.Failure, StatusCode = e.StatusCode, Exception = e }));
            return false;
        }
        catch (Exception e)
        {
            _logger.Error("Caught an exception while trying to get a ticket");
            _logger.Error(e);
            Raise(() => OnAdmissionFailed?.Invoke(this, new ChatAdmissionFailedModel
            {
                Failure = _config.TicketProvider != null ? ChatAdmissionFailure.TicketProviderFailed : ChatAdmissionFailure.ForumUnreachable,
                Exception = e
            }));
            return false;
        }

        try
        {
            using var response = await SendPastChallengeAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, ApiUri("sessions"));
                request.Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string> { ["ticket"] = ticket }),
                    Encoding.UTF8, "application/json");
                var origin = Origin();
                if (origin != null) request.Headers.TryAddWithoutValidation("Origin", origin);
                return request;
            }, ct);
            // Still a challenge after having had a go at solving it. That's not the chat host turning the ticket down, it
            // never saw it. (A 203 also counts as success as far as HttpClient is concerned, which it very much isn't)
            var challenged = await EphyraChallenge.IsChallengeAsync(response, ct);
            if (!response.IsSuccessStatusCode || challenged)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                var status = (int)response.StatusCode;
                _logger.Error(challenged
                    ? $"Couldn't get the ticket to the chat host, there's a challenge in the way ({status})"
                    : $"Chat host wouldn't take the ticket. Returned {status}: {body}");
                Raise(() => OnAdmissionFailed?.Invoke(this, new ChatAdmissionFailedModel
                {
                    Failure = challenged ? ChatAdmissionFailure.ChallengeFailed : ChatAdmissionFailure.ChatHostRefused,
                    StatusCode = status
                }));
                return false;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception e)
        {
            _logger.Error("Caught an exception while swapping the ticket for a session");
            _logger.Error(e);
            Raise(() => OnAdmissionFailed?.Invoke(this, new ChatAdmissionFailedModel
                { Failure = ChatAdmissionFailure.ChatHostRefused, Exception = e }));
            return false;
        }

        _logger.Info("Got a new chat session");
        Raise(() => OnSessionEstablished?.Invoke(this));
        return true;
    }

    #endregion

    #region Incoming frames

    private void HandleFrame(Connection connection, ReadOnlyMemory<byte> utf8)
    {
        using var document = JsonDocument.Parse(utf8);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("t", out var typeElement) ||
            typeElement.ValueKind != JsonValueKind.String)
        {
            _logger.Info($"Received something from the chat host which isn't a frame: {Encoding.UTF8.GetString(utf8.Span)}");
            return;
        }

        var type = typeElement.GetString()!;
        if (_logger.IsTraceEnabled) _logger.Trace($"<= {Encoding.UTF8.GetString(utf8.Span)}");
        switch (type)
        {
            case "pong":
                // Nothing to do, the receive loop already noted that something came in
                return;
            case "welcome":
                HandleWelcome(connection, root.Deserialize<WelcomeFrame>(JsonOptions)!);
                return;
            case "joined":
                HandleJoined(root.Deserialize<JoinedFrame>(JsonOptions)!);
                return;
            case "left":
                HandleLeft(root.Deserialize<LeftFrame>(JsonOptions)!);
                return;
            case "resync":
                HandleResync(root.Deserialize<RoomFrame>(JsonOptions)!);
                return;
            case "presence":
                HandlePresence(root.Deserialize<PresenceFrame>(JsonOptions)!);
                return;
            case "principal_changed":
                HandlePrincipalChanged(root.Deserialize<PrincipalFrame>(JsonOptions)!);
                return;
            case "entry":
                EntryFrame entry;
                try
                {
                    entry = root.Deserialize<EntryFrame>(JsonOptions)!;
                }
                catch (JsonException)
                {
                    // Something in it isn't the type we took it to be. The entry is lost to us, but the room has still
                    // moved on by one. If the cursor didn't, everything after this would look like it came after a
                    // gap, and the rejoin to fill the gap would only serve up this same entry again
                    if (root.TryGetProperty("chat_room_uuid", out var entryRoom) && entryRoom.ValueKind == JsonValueKind.String &&
                        root.TryGetProperty("room_seq", out var entrySeq) && entrySeq.ValueKind == JsonValueKind.Number &&
                        entrySeq.TryGetInt64(out var unreadableSeq))
                    {
                        AdvanceRoom(entryRoom.GetString()!, unreadableSeq, out _);
                    }

                    throw;
                }

                HandleEntry(entry);
                return;
            case "side_room_changed":
                HandleSideRoomChanged(root.Deserialize<SideRoomChangedFrame>(JsonOptions)!);
                return;
            case "elided":
                // Something happened at this sequence that we're not allowed to see. Only the cursor moves
                var elided = root.Deserialize<RoomFrame>(JsonOptions)!;
                if (elided.RoomSeq != null) AdvanceRoom(elided.ChatRoomUuid, elided.RoomSeq.Value, out _);
                return;
            case "rendered":
                // Same message, fresh HTML. Its state sequence is all we keep
                var rendered = root.Deserialize<RenderedFrame>(JsonOptions)!;
                _messageStates.Update(rendered.ChatMessageUuid, ChatRowParser.Parse(rendered.Html)?.MessageStateSeq);
                return;
            case "command_ack":
                HandleCommandAck(root.Deserialize<CommandAckFrame>(JsonOptions)!);
                return;
            case "error":
                HandleError(root.Deserialize<ErrorFrame>(JsonOptions)!);
                return;
            case "link_state":
                var linkState = root.Deserialize<LinkStateFrame>(JsonOptions)!;
                if (linkState.State == null) return;
                _logger.Info($"Chat link state is now {linkState.State}");
                LinkState = linkState.State;
                Raise(() => OnLinkStateChanged?.Invoke(this, linkState.State));
                return;
            case "own_reactions":
            case "emoticons_changed":
            case "uploads":
                // Only of interest to something with a UI
                _logger.Debug($"Ignoring {type} frame");
                return;
            default:
                var json = Encoding.UTF8.GetString(utf8.Span);
                _logger.Info($"Received a frame which was not handled: {json}");
                Raise(() => OnUnknownFrame?.Invoke(this, type, json));
                return;
        }
    }

    private void HandleWelcome(Connection connection, WelcomeFrame frame)
    {
        PrincipalUuid = frame.PrincipalUuid;
        DisplayName = frame.DisplayName;
        LinkState = frame.LinkState ?? "linked";
        connection.WelcomedAt = DateTime.UtcNow;
        connection.Welcomed = true;
        _logger.Info($"Welcomed to chat as {frame.DisplayName} ({frame.PrincipalUuid}), link state is {LinkState}");
        Raise(() => OnConnected?.Invoke(this, new ChatWelcomeModel
        {
            PrincipalUuid = frame.PrincipalUuid,
            DisplayName = frame.DisplayName,
            LinkState = frame.LinkState ?? "linked",
            EmoticonRevision = frame.EmoticonRevision,
            UploadsAvailable = frame.UploadsAvailable,
            SideRoomUuids = frame.SideRooms?.Where(room => room.ChatRoomUuid != null).Select(room => room.ChatRoomUuid!).ToList() ?? []
        }));
        _ = Task.Run(() => PingLoopAsync(connection));
        _ = Task.Run(() => JoinDesiredRoomsAsync(connection));
        // Whether or not side rooms are followed: one that was opened to say something in shouldn't stay subscribed
        // (and get rejoined after every reconnect) for as long as the process lives
        if (_config.SideRoomIdleTimeout != null) _ = Task.Run(() => SideRoomIdleLoopAsync(connection));
    }

    private async Task JoinDesiredRoomsAsync(Connection connection)
    {
        List<string> rooms;
        lock (_stateLock)
        {
            // Home first, it's the one that matters. Side rooms can wait their turn
            rooms = _rooms.Values.Where(room => room.Desired)
                .OrderBy(room => string.Equals(room.Uuid, MainRoomUuid, StringComparison.OrdinalIgnoreCase) ? 0 : room.IsSide ? 2 : 1)
                .Select(room => room.Uuid).ToList();
        }

        try
        {
            var first = true;
            foreach (var room in rooms)
            {
                // Web client spaces its joins out like this, presumably the host rate limits them
                if (!first) await Task.Delay(TimeSpan.FromMilliseconds(600 + Random.Shared.Next(400)), connection.Cts.Token);
                first = false;
                await SendJoinAsync(room, false);
            }
        }
        catch (OperationCanceledException)
        {
            // Connection went away
        }
        catch (Exception e)
        {
            _logger.Error("Failed to join rooms after connecting");
            _logger.Error(e);
        }
    }

    private void HandleJoined(JoinedFrame frame)
    {
        bool resumed;
        var streamed = frame.ChatRoomStream;
        var stream = BuildStream(frame.ChatRoomUuid, streamed?.ChatRoomStreamProvider, streamed?.ChatRoomStreamSource, streamed?.ChatRoomStreamUrl);
        // There's one spot at the top of the room and a featured stream has it, whatever else the join says is pinned
        var pin = stream == null ? frame.ChatRoomMotd : null;
        var motd = BuildMotd(frame.ChatRoomUuid, pin?.ChatMessageUuid, pin?.ChatRoomMotdHtml, pin?.ChatRoomMotdPreviewHtml,
            pin?.AuthorPrincipalUuid, pin?.AuthorDisplayName, pin?.AuthorAvatarUrl);
        var sideRoom = frame.ChatRoomKind == SideRoomKindName ? BuildSideRoom(frame) : null;
        List<TaskCompletionSource<string?>>? waiters;
        bool asked;
        lock (_stateLock)
        {
            var room = GetRoom(frame.ChatRoomUuid);
            asked = room.Joining;
            resumed = room.Joining && room.JoinSentWithCursor;
            // The join says what's pinned right now. Any pins in the replay that follows are older than this or the same
            room.Motd = motd;
            room.Stream = stream;
            room.Joined = true;
            room.Joining = false;
            room.JoinFailures = 0;
            room.Kind = frame.ChatRoomKind;
            room.ReplayThrough = frame.HeadSeq;
            room.ReplayIsHistory = !resumed;
            room.LastActivity = DateTime.UtcNow;
            // An empty room has nothing to replay, so this is the only chance to learn where the cursor is
            if (frame.HeadSeq == 0 && room.LastSeq == null) room.LastSeq = 0;
            if (sideRoom != null)
            {
                // Where the newest message is only ever comes from side_room_changed, hang onto what that said
                sideRoom.LastMessageSeq = room.SideRoom?.LastMessageSeq ?? room.AnnouncedLastMessageSeq;
                if (room.SideRoom?.ReadSeq > (sideRoom.ReadSeq ?? 0)) sideRoom.ReadSeq = room.SideRoom.ReadSeq;
                // Nobody has to have asked for this join: it's also what opening a side room is answered with
                if (_config.FollowSideRooms) room.Desired = true;
            }

            room.SideRoom = sideRoom;
            waiters = room.JoinWaiters;
            room.JoinWaiters = null;
        }

        _logger.Info($"Joined {frame.ChatRoomUuid} ({frame.ChatRoomKind}{(sideRoom == null ? string.Empty : $", {sideRoom.Kind}, {sideRoom.Members.Count} member(s)")}), " +
                     $"head sequence is {frame.HeadSeq}, resumed => {resumed}, pinned message => {motd?.MessageUuid ?? "none"}, " +
                     $"featured stream => {(stream == null ? "none" : $"{stream.Provider}/{stream.Source}")}");
        if (frame.Members != null) RememberMembers(frame.Members);
        Raise(() => OnRoomJoined?.Invoke(this, new ChatRoomJoinedModel
        {
            RoomUuid = frame.ChatRoomUuid, RoomKind = frame.ChatRoomKind, HeadSeq = frame.HeadSeq, Resumed = resumed, Motd = motd,
            Stream = stream, SideRoom = sideRoom
        }));
        if (waiters != null)
        {
            foreach (var waiter in waiters) waiter.TrySetResult(null);
        }

        // The answer to an open is a join nobody asked for. For a direct chat one we did ask for will do as well, as
        // there's only the one room per pair. For a group it won't: several principals always make a new group, and
        // a join we sent ourselves is for one there already was, which may well have the same people in it
        var pending = _pendingSideRoomOpen;
        if (pending != null && sideRoom != null && AnswersOpen(pending, sideRoom) && !(asked && pending.Principals.Count > 1))
        {
            pending.Answer.TrySetResult((sideRoom, null));
        }
    }

    // The host doesn't say which open_side_room a join is the answer to, so go by whether it's the room that was asked for
    private static bool AnswersOpen(PendingSideRoomOpen pending, ChatSideRoomModel room)
    {
        var wanted = pending.Principals.Count == 1 ? ChatSideRoomKind.Direct : ChatSideRoomKind.Group;
        if (room.Kind != wanted) return false;
        // A join that doesn't list who's in the room gives nothing more to go on
        if (room.Members.Count == 0) return true;
        return pending.Principals.All(principal =>
            room.Members.Any(member => string.Equals(member.PrincipalUuid, principal, StringComparison.OrdinalIgnoreCase)));
    }

    private static ChatSideRoomModel BuildSideRoom(JoinedFrame frame)
    {
        // Same as the web client: anything that doesn't say it's a group is a pair
        var kind = frame.SideRoomKind == "group" ? ChatSideRoomKind.Group : ChatSideRoomKind.Direct;
        var members = new List<ChatSideRoomMemberModel>();
        foreach (var item in frame.Members ?? [])
        {
            var member = BuildMember(item.PrincipalUuid, item.DisplayName, item.AvatarUrl, ToTimestamp(item.AddedAt));
            if (member == null || members.Any(known => string.Equals(known.PrincipalUuid, member.PrincipalUuid, StringComparison.OrdinalIgnoreCase))) continue;
            members.Add(member);
        }

        return new ChatSideRoomModel
        {
            RoomUuid = frame.ChatRoomUuid,
            Kind = kind,
            // A pair has neither, whatever the host might send along
            Title = kind == ChatSideRoomKind.Group && !string.IsNullOrWhiteSpace(frame.Title) ? frame.Title : null,
            OwnerPrincipalUuid = kind == ChatSideRoomKind.Group && !string.IsNullOrEmpty(frame.OwnerPrincipalUuid) ? frame.OwnerPrincipalUuid : null,
            Slug = string.IsNullOrEmpty(frame.Slug) ? null : frame.Slug,
            Members = members,
            ReadSeq = frame.ReadSeq is >= 0 ? frame.ReadSeq : 0
        };
    }

    private static ChatSideRoomMemberModel? BuildMember(string? principalUuid, string? displayName, string? avatarUrl, DateTimeOffset? addedAt)
    {
        if (string.IsNullOrEmpty(principalUuid) || string.IsNullOrEmpty(displayName)) return null;
        return new ChatSideRoomMemberModel
        {
            PrincipalUuid = principalUuid, DisplayName = displayName, AvatarUrl = ToUri(avatarUrl), AddedAt = addedAt
        };
    }

    // The host has been seen sending times as Unix seconds and the web client reads some as ISO 8601, so take either
    private static DateTimeOffset? ToTimestamp(JsonElement? value)
    {
        if (value is not { } element) return null;
        try
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var unix) && unix > 0) return DateTimeOffset.FromUnixTimeSeconds(unix);
            if (element.ValueKind == JsonValueKind.String) return ChatRowParser.Timestamp(element.GetString());
        }
        catch (ArgumentOutOfRangeException)
        {
            // Not a time anyone could mean
        }

        return null;
    }

    private static ChatStreamModel? BuildStream(string roomUuid, string? provider, string? source, string? url)
    {
        if (string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(source)) return null;
        return new ChatStreamModel { RoomUuid = roomUuid, Provider = provider, Source = source, Url = string.IsNullOrEmpty(url) ? null : url };
    }

    private ChatMotdModel? BuildMotd(string roomUuid, string? messageUuid, string? html, string? previewHtml,
        string? authorUuid, string? authorName, string? authorAvatar)
    {
        if (string.IsNullOrEmpty(messageUuid)) return null;
        ChatPrincipalModel? author = null;
        if (!string.IsNullOrEmpty(authorUuid))
        {
            _directory.TryGetValue(authorUuid, out var known);
            author = new ChatPrincipalModel
            {
                PrincipalUuid = authorUuid,
                DisplayName = authorName ?? known?.DisplayName ?? string.Empty,
                AvatarUrl = ToUri(authorAvatar) ?? known?.AvatarUrl,
                Badges = known?.Badges ?? []
            };
        }

        return new ChatMotdModel
        {
            RoomUuid = roomUuid,
            MessageUuid = messageUuid,
            Html = html ?? string.Empty,
            PreviewHtml = previewHtml ?? html ?? string.Empty,
            Author = author
        };
    }

    private void HandleLeft(LeftFrame frame)
    {
        lock (_stateLock)
        {
            var room = GetRoom(frame.ChatRoomUuid);
            room.Joined = false;
            room.Joining = false;
            room.Desired = false;
            room.Presence = new Dictionary<string, ChatPrincipalModel>(StringComparer.OrdinalIgnoreCase);
            room.WatchingGuests = 0;
            // Being dropped from a side room means we're no longer in it, and its log isn't ours to resume anymore
            if (room.IsSide)
            {
                room.SideRoom = null;
                room.LastSeq = null;
            }

            FailJoinWaiters(room, frame.Reason ?? "left");
        }

        _logger.Info($"Left {frame.ChatRoomUuid}, reason: {frame.Reason}");
        Raise(() => OnRoomLeft?.Invoke(this, frame.ChatRoomUuid, frame.Reason));
    }

    // Caller must hold _stateLock
    private static void FailJoinWaiters(RoomState room, string reason)
    {
        if (room.JoinWaiters == null) return;
        foreach (var waiter in room.JoinWaiters) waiter.TrySetResult(reason);
        room.JoinWaiters = null;
    }

    private void HandleSideRoomChanged(SideRoomChangedFrame frame)
    {
        if (string.IsNullOrEmpty(frame.ChatRoomUuid)) return;
        var change = frame.Change switch
        {
            "opened" => ChatSideRoomChange.Opened,
            "closed" => ChatSideRoomChange.Closed,
            "message" => ChatSideRoomChange.Message,
            "members" => ChatSideRoomChange.Members,
            "title" => ChatSideRoomChange.Title,
            "owner" => ChatSideRoomChange.Owner,
            "read" => ChatSideRoomChange.Read,
            _ => ChatSideRoomChange.Unknown
        };
        var join = false;
        lock (_stateLock)
        {
            if (change == ChatSideRoomChange.Closed)
            {
                // We're out of it. Nothing more is to be sent for the room, the host no longer knows it as ours
                if (_rooms.TryGetValue(frame.ChatRoomUuid, out var closed))
                {
                    closed.Desired = false;
                    closed.Joined = false;
                    closed.Joining = false;
                    closed.SideRoom = null;
                    closed.LastSeq = null;
                    FailJoinWaiters(closed, "closed");
                }

                _readPositions.Remove(frame.ChatRoomUuid);
            }
            else
            {
                var room = GetRoom(frame.ChatRoomUuid);
                room.Kind ??= SideRoomKindName;
                if (frame.LastMessageSeq > (room.AnnouncedLastMessageSeq ?? 0)) room.AnnouncedLastMessageSeq = frame.LastMessageSeq;
                if (room.SideRoom is { } known && (frame.LastMessageSeq > (known.LastMessageSeq ?? 0) || frame.ReadSeq > (known.ReadSeq ?? 0)))
                {
                    // Positions only ever move forward. A new object as the old one may be in an event handler's hands
                    room.SideRoom = CopySideRoom(known, lastMessageSeq: Math.Max(frame.LastMessageSeq ?? 0, known.LastMessageSeq ?? 0),
                        readSeq: Math.Max(frame.ReadSeq ?? 0, known.ReadSeq ?? 0));
                }

                if (_config.FollowSideRooms && change == ChatSideRoomChange.Message && room is { Joined: false, Joining: false } && IsConnected())
                {
                    // Not somewhere we've been keeping up with, so pick it up from just before the message this is
                    // about. That way the message arrives as the one thing we missed rather than buried in a backlog
                    // of things that were said long before, none of which should be acted on now
                    if (room.LastSeq == null && frame.LastMessageSeq is > 0) room.LastSeq = frame.LastMessageSeq - 1;
                    room.Desired = true;
                    join = true;
                }
            }
        }

        _logger.Debug($"Side room {frame.ChatRoomUuid} changed: {frame.Change}, last message => {frame.LastMessageSeq}, read => {frame.ReadSeq}");
        Raise(() => OnSideRoomChanged?.Invoke(this, new ChatSideRoomChangedModel
        {
            RoomUuid = frame.ChatRoomUuid, Change = change, RawChange = frame.Change, LastMessageSeq = frame.LastMessageSeq, ReadSeq = frame.ReadSeq
        }));
        if (join) _ = SendJoinAsync(frame.ChatRoomUuid, false);
    }

    private static ChatSideRoomModel CopySideRoom(ChatSideRoomModel room, List<ChatSideRoomMemberModel>? members = null,
        long? lastMessageSeq = null, long? readSeq = null)
    {
        return new ChatSideRoomModel
        {
            RoomUuid = room.RoomUuid,
            Kind = room.Kind,
            Title = room.Title,
            Slug = room.Slug,
            OwnerPrincipalUuid = room.OwnerPrincipalUuid,
            Members = members ?? room.Members,
            LastMessageSeq = lastMessageSeq ?? room.LastMessageSeq,
            ReadSeq = readSeq ?? room.ReadSeq
        };
    }

    // With FollowSideRooms on a side room gets subscribed the moment somebody says something in it. Left at that the
    // list only ever grows, and every one of them is another join to get through after a reconnect. So the ones
    // nobody has said anything in for a while are dropped again. We stay a member, the host still says when somebody
    // posts there, and that's when it gets picked back up
    private async Task SideRoomIdleLoopAsync(Connection connection)
    {
        var ct = connection.Cts.Token;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (_config.SideRoomIdleTimeout is not { } timeout) continue;
                List<string> idle;
                lock (_stateLock)
                {
                    var cutoff = DateTime.UtcNow - timeout;
                    idle = _rooms.Values.Where(room => room is { IsSide: true, Joined: true } && room.LastActivity < cutoff)
                        .Select(room => room.Uuid).ToList();
                }

                foreach (var room in idle)
                {
                    _logger.Debug($"Nothing has happened in side room {room} for a while, unsubscribing from it");
                    await UnsubscribeRoomAsync(room);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Connection went away
        }
        catch (Exception e)
        {
            _logger.Error("Side room idle loop died");
            _logger.Error(e);
        }
    }

    // The host can't (or won't) replay from our cursor. The subscription is gone until we join again from the top
    private void HandleResync(RoomFrame frame)
    {
        bool desired;
        lock (_stateLock)
        {
            var room = GetRoom(frame.ChatRoomUuid);
            room.Joined = false;
            room.Joining = false;
            room.LastSeq = null;
            desired = room.Desired;
        }

        _logger.Info($"Chat host asked us to resync {frame.ChatRoomUuid}");
        if (desired) _ = SendJoinAsync(frame.ChatRoomUuid, true);
    }

    private void HandlePresence(PresenceFrame frame)
    {
        var principals = Remember(frame.Principals ?? [], true);
        var watchingGuests = frame.WatchingGuests is { ValueKind: JsonValueKind.Number } guests && guests.TryGetInt32(out var count) && count > 0 ? count : 0;
        List<ChatPrincipalModel> joined;
        List<ChatPrincipalModel> parted;
        lock (_stateLock)
        {
            var room = GetRoom(frame.ChatRoomUuid);
            room.WatchingGuests = watchingGuests;
            var current = new Dictionary<string, ChatPrincipalModel>(StringComparer.OrdinalIgnoreCase);
            foreach (var principal in principals) current[principal.PrincipalUuid] = principal;
            joined = current.Values.Where(principal => !room.Presence.ContainsKey(principal.PrincipalUuid)).ToList();
            parted = room.Presence.Values.Where(principal => !current.ContainsKey(principal.PrincipalUuid)).ToList();
            room.Presence = current;
        }

        _logger.Debug($"Presence for {frame.ChatRoomUuid}: {principals.Count} present, {joined.Count} joined, {parted.Count} parted");
        Raise(() => OnPresence?.Invoke(this, frame.ChatRoomUuid, principals));
        if (joined.Count > 0) Raise(() => OnUsersJoined?.Invoke(this, frame.ChatRoomUuid, joined));
        if (parted.Count > 0) Raise(() => OnUsersParted?.Invoke(this, frame.ChatRoomUuid, parted));
    }

    // Somebody changed their name, avatar or badges. Not tied to a room, and not a sign that they're around
    private void HandlePrincipalChanged(PrincipalFrame frame)
    {
        if (string.IsNullOrEmpty(frame.PrincipalUuid) || string.IsNullOrEmpty(frame.DisplayName)) return;
        _directory.TryGetValue(frame.PrincipalUuid, out var previous);
        var principal = new ChatPrincipalModel
        {
            PrincipalUuid = frame.PrincipalUuid,
            DisplayName = frame.DisplayName,
            AvatarUrl = ToUri(frame.AvatarUrl),
            Badges = frame.Badges ?? []
        };
        _directory[principal.PrincipalUuid] = principal;
        lock (_stateLock)
        {
            foreach (var room in _rooms.Values)
            {
                if (room.Presence.TryGetValue(principal.PrincipalUuid, out var present))
                {
                    // Whether they're watching the stream is a matter for the presence list, not for their profile
                    room.Presence[principal.PrincipalUuid] = present.Watching
                        ? new ChatPrincipalModel
                        {
                            PrincipalUuid = principal.PrincipalUuid, DisplayName = principal.DisplayName, AvatarUrl = principal.AvatarUrl,
                            Badges = principal.Badges, Watching = true
                        }
                        : principal;
                }

                if (room.SideRoom is { } sideRoom && sideRoom.Members.Any(member => string.Equals(member.PrincipalUuid, principal.PrincipalUuid, StringComparison.OrdinalIgnoreCase)))
                {
                    room.SideRoom = CopySideRoom(sideRoom, sideRoom.Members.Select(member =>
                        string.Equals(member.PrincipalUuid, principal.PrincipalUuid, StringComparison.OrdinalIgnoreCase)
                            ? new ChatSideRoomMemberModel
                            {
                                PrincipalUuid = member.PrincipalUuid, DisplayName = principal.DisplayName,
                                AvatarUrl = principal.AvatarUrl ?? member.AvatarUrl, AddedAt = member.AddedAt
                            }
                            : member).ToList());
                }

                if (room.Motd?.Author == null || !string.Equals(room.Motd.Author.PrincipalUuid, principal.PrincipalUuid, StringComparison.OrdinalIgnoreCase)) continue;
                // A new object rather than a change to the old one, which event handlers may still be holding on to
                room.Motd = new ChatMotdModel
                {
                    RoomUuid = room.Motd.RoomUuid, MessageUuid = room.Motd.MessageUuid, Html = room.Motd.Html,
                    PreviewHtml = room.Motd.PreviewHtml, Author = principal
                };
            }
        }

        if (string.Equals(principal.PrincipalUuid, PrincipalUuid, StringComparison.OrdinalIgnoreCase)) DisplayName = principal.DisplayName;
        _logger.Info($"Profile of {principal.PrincipalUuid} changed: {previous?.DisplayName ?? "(not seen before)"} => {principal.DisplayName}");
        Raise(() => OnPrincipalChanged?.Invoke(this, principal, previous));
    }

    private List<ChatPrincipalModel> Remember(List<PrincipalFrame> frames, bool presence = false)
    {
        var principals = new List<ChatPrincipalModel>();
        foreach (var frame in frames)
        {
            if (frame.PrincipalUuid == null) continue;
            var principal = new ChatPrincipalModel
            {
                PrincipalUuid = frame.PrincipalUuid,
                DisplayName = frame.DisplayName ?? string.Empty,
                AvatarUrl = ToUri(frame.AvatarUrl),
                Badges = frame.Badges ?? []
            };
            _directory[principal.PrincipalUuid] = principal;
            // Watching the stream is only true of them in this room at this moment, so it stays out of the directory
            if (presence && frame.Watching is { ValueKind: JsonValueKind.True })
            {
                principal = new ChatPrincipalModel
                {
                    PrincipalUuid = principal.PrincipalUuid, DisplayName = principal.DisplayName, AvatarUrl = principal.AvatarUrl,
                    Badges = principal.Badges, Watching = true
                };
            }

            principals.Add(principal);
        }

        return principals;
    }

    // Members of a side room come without badges, so they only fill in what isn't known about somebody yet instead of
    // replacing it the way a presence list does
    private void RememberMembers(List<PrincipalFrame> frames)
    {
        foreach (var frame in frames)
        {
            if (string.IsNullOrEmpty(frame.PrincipalUuid) || string.IsNullOrEmpty(frame.DisplayName)) continue;
            _directory.AddOrUpdate(frame.PrincipalUuid, uuid => new ChatPrincipalModel
            {
                PrincipalUuid = uuid, DisplayName = frame.DisplayName, AvatarUrl = ToUri(frame.AvatarUrl), Badges = frame.Badges ?? []
            }, (uuid, known) => new ChatPrincipalModel
            {
                PrincipalUuid = uuid,
                DisplayName = frame.DisplayName,
                AvatarUrl = ToUri(frame.AvatarUrl) ?? known.AvatarUrl,
                Badges = frame.Badges is { Count: > 0 } ? frame.Badges : known.Badges
            });
        }
    }

    private static Uri? ToUri(string? value)
    {
        return !string.IsNullOrEmpty(value) && Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out var uri) ? uri : null;
    }

    /// <summary>
    /// Move a room's cursor on to seq. False if the entry should be thrown away, either because we've already had it or
    /// because there's a hole before it (in which case the room gets rejoined from the cursor to fill it in)
    /// </summary>
    private bool AdvanceRoom(string roomUuid, long seq, out ChatEntryOrigin origin)
    {
        origin = ChatEntryOrigin.Live;
        var rejoin = false;
        lock (_stateLock)
        {
            var room = GetRoom(roomUuid);
            if (room.LastSeq != null && seq <= room.LastSeq) return false;
            if (room.LastSeq != null && seq != room.LastSeq + 1)
            {
                if (room.Joining) return false;
                room.Joining = true;
                rejoin = true;
            }
            else
            {
                room.LastSeq = seq;
                room.LastActivity = DateTime.UtcNow;
                if (room.ReplayThrough != null && seq <= room.ReplayThrough)
                {
                    origin = room.ReplayIsHistory ? ChatEntryOrigin.History : ChatEntryOrigin.Recovered;
                }
            }
        }

        if (!rejoin) return true;
        _logger.Info($"Missed something in {roomUuid} (got sequence {seq}), rejoining from the cursor to fill the gap");
        _ = SendJoinAsync(roomUuid, false);
        return false;
    }

    private void HandleEntry(EntryFrame frame)
    {
        if (!AdvanceRoom(frame.ChatRoomUuid, frame.RoomSeq, out var origin))
        {
            _logger.Debug($"Dropping entry {frame.RoomSeq} for {frame.ChatRoomUuid} as it's a duplicate or out of order");
            return;
        }

        // Only our own posts come back with a nonce on them, so the host took something we sent
        if (frame.ClientNonce != null && origin == ChatEntryOrigin.Live) _postPacer.Succeeded();

        var row = ChatRowParser.Parse(frame.Html);
        var at = frame.At == null ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeSeconds(frame.At.Value);
        switch (frame.Kind)
        {
            case EntryKinds.MessagePosted:
            case EntryKinds.MessageRevised:
            case EntryKinds.MessageRestored:
            {
                if (frame.ChatMessageUuid == null) break;
                var stateSeq = frame.MessageStateSeq ?? row?.MessageStateSeq ?? frame.RoomSeq;
                _messageStates.Update(frame.ChatMessageUuid, stateSeq);
                var message = BuildMessage(frame, row, stateSeq, at, origin);
                switch (frame.Kind)
                {
                    case EntryKinds.MessagePosted:
                        Raise(() => OnMessagePosted?.Invoke(this, message));
                        break;
                    case EntryKinds.MessageRevised:
                        Raise(() => OnMessageRevised?.Invoke(this, message));
                        break;
                    default:
                        Raise(() => OnMessageRestored?.Invoke(this, message));
                        break;
                }

                break;
            }
            case EntryKinds.MessageTombstoned:
            case EntryKinds.MessagePurged:
            {
                if (frame.ChatMessageUuid == null) break;
                if (frame.Kind == EntryKinds.MessagePurged) _messageStates.Remove(frame.ChatMessageUuid);
                else _messageStates.Update(frame.ChatMessageUuid, frame.MessageStateSeq ?? frame.RoomSeq);
                var deletion = new ChatMessageDeletedModel
                {
                    RoomUuid = frame.ChatRoomUuid,
                    RoomSeq = frame.RoomSeq,
                    MessageUuid = frame.ChatMessageUuid,
                    ActorPrincipalUuid = frame.ActorPrincipalUuid,
                    At = at,
                    Purged = frame.Kind == EntryKinds.MessagePurged,
                    Reason = frame.Reason,
                    Origin = origin
                };
                Raise(() => OnMessageDeleted?.Invoke(this, deletion));
                break;
            }
            case EntryKinds.MessageReactionSet:
            {
                if (frame.ChatMessageUuid == null) break;
                // Reactions don't move a message's state, so the entry's own sequence is of no use here
                _messageStates.Update(frame.ChatMessageUuid, row?.MessageStateSeq);
                var reaction = new ChatReactionModel
                {
                    RoomUuid = frame.ChatRoomUuid,
                    RoomSeq = frame.RoomSeq,
                    MessageUuid = frame.ChatMessageUuid,
                    PrincipalUuid = frame.PrincipalUuid ?? frame.ActorPrincipalUuid,
                    ReactionCode = frame.ReactionCode,
                    At = at,
                    MessageAuthorPrincipalUuid = row?.AuthorPrincipalUuid,
                    Reactions = row?.Reactions ?? [],
                    Origin = origin
                };
                Raise(() => OnReaction?.Invoke(this, reaction));
                break;
            }
            case EntryKinds.RoomSubtitleSet:
                Raise(() => OnSubtitleChanged?.Invoke(this, frame.ChatRoomUuid, frame.ChatRoomSubtitle));
                break;
            case EntryKinds.RoomMotdSet:
            {
                var motd = BuildMotd(frame.ChatRoomUuid, frame.ChatMessageUuid, frame.ChatRoomMotdHtml, frame.ChatRoomMotdPreviewHtml,
                    frame.AuthorPrincipalUuid, frame.AuthorDisplayName, frame.AuthorAvatarUrl);
                // Pins out of a replay are old news, the join it came with already said what's pinned now
                var tookStreamDown = false;
                if (origin == ChatEntryOrigin.Live)
                {
                    lock (_stateLock)
                    {
                        var room = GetRoom(frame.ChatRoomUuid);
                        room.Motd = motd;
                        // One spot at the top of the room: pinning a message takes a featured stream down. The host
                        // doesn't send a separate entry to say so
                        if (motd != null && room.Stream != null)
                        {
                            room.Stream = null;
                            tookStreamDown = true;
                        }
                    }
                }

                Raise(() => OnMotdChanged?.Invoke(this, frame.ChatRoomUuid, motd, origin));
                if (tookStreamDown) Raise(() => OnStreamChanged?.Invoke(this, frame.ChatRoomUuid, null, origin));
                break;
            }
            case EntryKinds.RoomStreamSet:
            {
                var stream = BuildStream(frame.ChatRoomUuid, frame.ChatRoomStreamProvider, frame.ChatRoomStreamSource, frame.ChatRoomStreamUrl);
                // Same as pins: out of a replay it's old news, the join already said what's featured now
                var tookPinDown = false;
                if (origin == ChatEntryOrigin.Live)
                {
                    lock (_stateLock)
                    {
                        var room = GetRoom(frame.ChatRoomUuid);
                        room.Stream = stream;
                        if (stream != null && room.Motd != null)
                        {
                            room.Motd = null;
                            tookPinDown = true;
                        }
                    }
                }

                Raise(() => OnStreamChanged?.Invoke(this, frame.ChatRoomUuid, stream, origin));
                if (tookPinDown) Raise(() => OnMotdChanged?.Invoke(this, frame.ChatRoomUuid, null, origin));
                break;
            }
            case EntryKinds.SanctionApplied:
            case EntryKinds.SanctionLifted:
            {
                var sanction = new ChatSanctionModel
                {
                    RoomUuid = frame.ChatRoomUuid,
                    RoomSeq = frame.RoomSeq,
                    Lifted = frame.Kind == EntryKinds.SanctionLifted,
                    SanctionUuid = ExtraString(frame, "chat_sanction_uuid"),
                    PrincipalUuid = frame.PrincipalUuid,
                    ActorPrincipalUuid = frame.ActorPrincipalUuid,
                    SanctionKind = ExtraString(frame, "sanction_kind"),
                    ExpiresAt = frame.Extra != null && frame.Extra.TryGetValue("expires_at", out var expires) ? ToTimestamp(expires) : null,
                    Reason = frame.Reason,
                    At = at,
                    Origin = origin,
                    Entry = frame
                };
                Raise(() => OnSanction?.Invoke(this, sanction));
                break;
            }
            case EntryKinds.SideRoomMemberAdded:
            case EntryKinds.SideRoomMemberLeft:
            case EntryKinds.SideRoomMemberRemoved:
            case EntryKinds.SideRoomTitleSet:
            case EntryKinds.SideRoomOwnerSet:
                HandleSideRoomEntry(frame, at, origin);
                break;
        }

        Raise(() => OnEntry?.Invoke(this, frame, origin));
    }

    private static string? ExtraString(EntryFrame frame, string name)
    {
        return frame.Extra != null && frame.Extra.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    // An entry that changes a side room itself: who's in it, what it's called, who owns it
    private void HandleSideRoomEntry(EntryFrame frame, DateTimeOffset? at, ChatEntryOrigin origin)
    {
        var kind = frame.Kind switch
        {
            EntryKinds.SideRoomMemberAdded => ChatSideRoomEventKind.MemberAdded,
            EntryKinds.SideRoomMemberLeft => ChatSideRoomEventKind.MemberLeft,
            EntryKinds.SideRoomMemberRemoved => ChatSideRoomEventKind.MemberRemoved,
            EntryKinds.SideRoomTitleSet => ChatSideRoomEventKind.TitleSet,
            _ => ChatSideRoomEventKind.OwnerSet
        };
        var subject = string.IsNullOrEmpty(frame.PrincipalUuid) ? null : frame.PrincipalUuid;
        var title = string.IsNullOrWhiteSpace(frame.Title) ? null : frame.Title;
        ChatSideRoomMemberModel? member = null;
        if (kind == ChatSideRoomEventKind.MemberAdded)
        {
            var addedAt = frame.Extra != null && frame.Extra.TryGetValue("added_at", out var added) ? ToTimestamp(added) : null;
            member = BuildMember(frame.PrincipalUuid, frame.DisplayName, frame.AvatarUrl, addedAt ?? at);
            if (member != null)
            {
                RememberMembers([new PrincipalFrame { PrincipalUuid = member.PrincipalUuid, DisplayName = member.DisplayName, AvatarUrl = frame.AvatarUrl }]);
            }
        }

        ChatSideRoomModel? state;
        lock (_stateLock)
        {
            var room = GetRoom(frame.ChatRoomUuid);
            // Only what happens after the join changes the room. Its member list was as of the head of the log, so
            // anything out of the replay is already in there
            if (origin == ChatEntryOrigin.Live && room.SideRoom is { } current)
            {
                bool IsSubject(ChatSideRoomMemberModel known) => string.Equals(known.PrincipalUuid, subject, StringComparison.OrdinalIgnoreCase);
                switch (kind)
                {
                    case ChatSideRoomEventKind.MemberAdded when member != null && !current.Members.Any(IsSubject):
                        room.SideRoom = CopySideRoom(current, [..current.Members, member]);
                        break;
                    case ChatSideRoomEventKind.MemberLeft or ChatSideRoomEventKind.MemberRemoved when current.Members.Any(IsSubject):
                        room.SideRoom = CopySideRoom(current, current.Members.Where(known => !IsSubject(known)).ToList());
                        break;
                    case ChatSideRoomEventKind.TitleSet when current.Kind == ChatSideRoomKind.Group:
                        room.SideRoom = CopySideRoom(current);
                        room.SideRoom.Title = title;
                        break;
                    case ChatSideRoomEventKind.OwnerSet when current.Kind == ChatSideRoomKind.Group && subject != null:
                        room.SideRoom = CopySideRoom(current);
                        room.SideRoom.OwnerPrincipalUuid = subject;
                        break;
                }
            }

            state = room.SideRoom;
        }

        var sideRoomEvent = new ChatSideRoomEventModel
        {
            RoomUuid = frame.ChatRoomUuid,
            RoomSeq = frame.RoomSeq,
            Kind = kind,
            PrincipalUuid = kind == ChatSideRoomEventKind.TitleSet ? null : subject,
            Member = member,
            Title = kind == ChatSideRoomEventKind.TitleSet ? title : null,
            ActorPrincipalUuid = frame.ActorPrincipalUuid,
            At = at,
            IsSelf = kind is ChatSideRoomEventKind.MemberLeft or ChatSideRoomEventKind.MemberRemoved && subject != null &&
                     string.Equals(subject, PrincipalUuid, StringComparison.OrdinalIgnoreCase),
            Origin = origin,
            Room = state
        };
        Raise(() => OnSideRoomEvent?.Invoke(this, sideRoomEvent));
    }

    private ChatMessageModel BuildMessage(EntryFrame frame, ChatRowModel? row, long stateSeq, DateTimeOffset? at, ChatEntryOrigin origin)
    {
        var authorUuid = row?.AuthorPrincipalUuid ?? frame.AuthorPrincipalUuid ?? frame.ActorPrincipalUuid ?? string.Empty;
        _directory.TryGetValue(authorUuid, out var known);
        var author = new ChatPrincipalModel
        {
            PrincipalUuid = authorUuid,
            DisplayName = row?.AuthorDisplayName ?? known?.DisplayName ?? string.Empty,
            AvatarUrl = ToUri(row?.AvatarUrl) ?? known?.AvatarUrl,
            // An empty badge list in the row is as likely to be "not rendered" as "has none"
            Badges = row?.Badges is { Count: > 0 } ? row.Badges : known?.Badges ?? []
        };
        // People who post but aren't in the presence list (hidden, or already gone) are still worth knowing by name
        if (authorUuid.Length > 0 && author.DisplayName.Length > 0 && known == null) _directory[authorUuid] = author;

        var revised = frame.Kind == EntryKinds.MessageRevised;
        DateTimeOffset? editedAt = revised ? at : null;
        if (editedAt == null && frame.EditedAt is { } edited)
        {
            if (edited.ValueKind == JsonValueKind.Number && edited.TryGetInt64(out var unix)) editedAt = DateTimeOffset.FromUnixTimeSeconds(unix);
            else if (edited.ValueKind == JsonValueKind.String) editedAt = ChatRowParser.Timestamp(edited.GetString());
        }
        // A restored message which had been edited before it was deleted doesn't say when, only that it was
        if (editedAt == null && row?.Revised == true && frame.Kind != EntryKinds.MessagePosted) editedAt = at;

        return new ChatMessageModel
        {
            RoomUuid = frame.ChatRoomUuid,
            RoomSeq = frame.RoomSeq,
            PostedSeq = row?.PostedSeq ?? (frame.Kind == EntryKinds.MessagePosted ? frame.RoomSeq : null),
            MessageStateSeq = stateSeq,
            MessageUuid = frame.ChatMessageUuid!,
            EntryUuid = frame.EntryUuid,
            Author = author,
            ActorPrincipalUuid = frame.ActorPrincipalUuid,
            BodyBbcode = frame.BodyBbcode ?? string.Empty,
            BodyHtml = row?.BodyHtml ?? string.Empty,
            RowHtml = frame.Html,
            Mentions = frame.Mentions?.Where(mention => mention.PrincipalUuid != null).Select(mention =>
                new ChatMentionModel { PrincipalUuid = mention.PrincipalUuid!, Present = mention.Present }).ToList() ?? [],
            Reactions = row?.Reactions ?? [],
            PostedAt = row?.PostedAt ?? at ?? DateTimeOffset.UtcNow,
            EditedAt = editedAt,
            Revision = frame.Revision ?? 1,
            ClientNonce = frame.ClientNonce,
            Imported = frame.Imported,
            Origin = origin
        };
    }

    private void HandleCommandAck(CommandAckFrame frame)
    {
        if (frame.ChatOperationUuid == null || !_operations.TryGetValue(frame.ChatOperationUuid, out var operation))
        {
            _logger.Debug($"Got an ack for operation {frame.ChatOperationUuid} which nobody is waiting on");
            return;
        }

        if (frame.Status == "applied")
        {
            _messageStates.Update(frame.ChatMessageUuid, frame.MessageStateSeq);
            _operationPacer.Succeeded();
        }
        // Pending means the host has it but hasn't decided yet. The waiter keeps asking until it has
        if (frame.Status == "pending") return;
        operation.Complete(new OperationReply(frame, null));
    }

    private void HandleError(ErrorFrame frame)
    {
        _logger.Info($"Chat host refused something: {frame.Code} (ref: {frame.Ref})");
        if (frame.Code == ErrorCodes.RateLimited)
        {
            // Slow down or the host ends up throwing us out. Operations are referred to by the UUID we gave them, which
            // is a v4. Posts go by their nonce and reactions by the message, both v7
            var isOperation = frame.Ref != null && (_operations.ContainsKey(frame.Ref) || (Guid.TryParse(frame.Ref, out var reference) && reference.Version == 4));
            var pacer = isOperation ? _operationPacer : _postPacer;
            var cooldown = pacer.RateLimited();
            _logger.Error($"Chat host is rate limiting our {(isOperation ? "edits and deletes" : "messages")}. Holding them back for " +
                          $"{cooldown.TotalSeconds:N1} seconds, then leaving {pacer.Interval.TotalMilliseconds:N0} ms between them");
        }

        if (frame.Ref != null && _operations.TryGetValue(frame.Ref, out var operation))
        {
            // Not found is only an answer to us asking after the operation. Otherwise it's a refusal like any other.
            // These are left to whoever is waiting on the operation, who knows how much time it has left and sends
            // things in turn. Answering from here is how a queue of errors turns into a flood of retries
            if (ErrorCodes.IsTransient(frame.Code) || (frame.Code == ErrorCodes.OperationNotFound && operation.AwaitingQuery))
            {
                operation.Signals.Writer.TryWrite(frame.Code!);
                return;
            }

            operation.Complete(new OperationReply(null, frame.Code ?? "unknown"));
            return;
        }

        // Opening a side room names no room, so its refusal is the one error that comes back referring to nothing
        if (frame.Ref == null && _pendingSideRoomOpen is { } pendingOpen && ErrorCodes.IsSideRoomOpenRefusal(frame.Code))
        {
            pendingOpen.Answer.TrySetResult((null, frame.Code));
            return;
        }

        if (frame.Ref != null)
        {
            RoomState? joining = null;
            var terminal = ErrorCodes.IsRoomDenial(frame.Code);
            lock (_stateLock)
            {
                if (_rooms.TryGetValue(frame.Ref, out var room) && room.Joining)
                {
                    room.Joining = false;
                    room.JoinFailures++;
                    joining = room;
                    if (terminal)
                    {
                        // A side room we're not let into is one we're no longer a member of. Trying again after every
                        // reconnect won't change that
                        if (room.IsSide)
                        {
                            room.Desired = false;
                            room.SideRoom = null;
                            room.LastSeq = null;
                        }

                        FailJoinWaiters(room, frame.Code ?? "refused");
                    }
                }
            }

            if (joining != null)
            {
                Raise(() => OnRoomJoinFailed?.Invoke(this, new ChatRoomJoinFailedModel
                    { RoomUuid = joining.Uuid, Code = frame.Code, Terminal = terminal }));
                if (!terminal) _ = RetryJoinAsync(joining.Uuid, joining.JoinFailures);
                return;
            }
        }

        Raise(() => OnError?.Invoke(this, new ChatErrorModel
            { Code = frame.Code, Ref = frame.Ref, IsTransient = ErrorCodes.IsTransient(frame.Code) }));
    }

    private async Task RetryJoinAsync(string roomUuid, int failures)
    {
        var connection = _connection;
        if (connection == null) return;
        var baseDelay = Math.Min(30_000, 1000 * Math.Pow(2, Math.Min(failures - 1, 5)));
        var delay = Math.Min(30_000, baseDelay + Random.Shared.NextDouble() * Math.Min(5000, baseDelay / 4));
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(delay), connection.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            // The reconnect will rejoin everything anyway
            return;
        }

        bool wanted;
        lock (_stateLock)
        {
            wanted = _rooms.TryGetValue(roomUuid, out var room) && room is { Desired: true, Joined: false, Joining: false };
        }

        if (wanted) await SendJoinAsync(roomUuid, false);
    }

    // Caller must hold _stateLock
    private RoomState GetRoom(string roomUuid)
    {
        if (_rooms.TryGetValue(roomUuid, out var room)) return room;
        room = new RoomState(roomUuid);
        _rooms[roomUuid] = room;
        return room;
    }

    #endregion

    #region Events

    private void Raise(Action action)
    {
        _events.Writer.TryWrite((action, DateTime.UtcNow.Ticks));
    }

    private async Task DispatchEventsAsync()
    {
        await foreach (var (handler, queuedTicks) in _events.Reader.ReadAllAsync())
        {
            Interlocked.Exchange(ref _dispatchingSince, queuedTicks);
            try
            {
                handler();
            }
            catch (Exception e)
            {
                _logger.Error("An event handler threw an exception");
                _logger.Error(e);
            }
            finally
            {
                Interlocked.Exchange(ref _dispatchingSince, 0);
            }
        }
    }

    #endregion
}
