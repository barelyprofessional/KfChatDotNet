namespace EphyraChatClient.Models;

public class EphyraClientConfigModel
{
    /// <summary>
    /// Public mount root of the chat host before /v1, e.g. https://kiwifarms.st/chat
    /// The WebSocket ends up being wss://kiwifarms.st/chat/v1/connect
    /// </summary>
    public required Uri ChatEndpoint { get; set; }
    /// <summary>
    /// Root of the forum which hands out tickets, e.g. https://kiwifarms.st
    /// </summary>
    public required Uri ForumBaseUri { get; set; }
    /// <summary>
    /// The room you think of as home, if there is one. The client joins it and keeps it joined, same as calling
    /// JoinRoom, and hangs onto the UUID as <see cref="EphyraClient.MainRoomUuid"/> so whatever is handling something
    /// that happened in a side room has somewhere to announce it without going looking for the setting
    /// </summary>
    public string? MainRoomUuid { get; set; }
    /// <summary>
    /// Whether to subscribe to side rooms (direct and group chats) as things happen in them. The host says so when
    /// somebody posts in one of ours whether we're subscribed or not; with this on the client joins the room from
    /// just before that message, so it comes through OnMessagePosted like any other. Without it you get
    /// OnSideRoomChanged and what to do about it is up to you
    /// </summary>
    public bool FollowSideRooms { get; set; }
    /// <summary>
    /// How long a subscribed side room can go without anything being said in it before the client unsubscribes from
    /// it again (it stays a member). Keeps the number of rooms to rejoin after a reconnect down. With
    /// <see cref="FollowSideRooms"/> on it resubscribes the moment somebody posts. With it off nothing does that for
    /// you: OnSideRoomChanged says when somebody posted and joining is your call. Null to stay subscribed for good
    /// </summary>
    public TimeSpan? SideRoomIdleTimeout { get; set; } = TimeSpan.FromMinutes(15);
    /// <summary>
    /// Cookies to start out with. To skip the ticket dance on startup this wants a still valid ephyra_chat_session.
    /// If you're not supplying a <see cref="TicketProvider"/> it also needs the forum cookies (xf_user, xf_session, etc.)
    /// An empty dictionary is fine, it just means the first connection attempt 401s and a ticket gets requested
    /// </summary>
    public Dictionary<string, string> Cookies { get; set; } = new();
    /// <summary>
    /// Domain the cookies get scoped to. Defaults to the host of <see cref="ForumBaseUri"/>
    /// </summary>
    public string? CookieDomain { get; set; }
    public string? Proxy { get; set; }
    public string? UserAgent { get; set; }
    /// <summary>
    /// Origin header sent with the WebSocket upgrade and the session POST, like a browser on the forum would.
    /// Defaults to the origin of <see cref="ForumBaseUri"/>. Set to an empty string to not send one at all
    /// </summary>
    public string? Origin { get; set; }
    /// <summary>
    /// Called whenever the chat host refuses our session and a fresh ticket is needed from the forum.
    /// Return the ticket (v4.public....) or throw. Leave null to have the client ask the forum itself using
    /// <see cref="Cookies"/>, which is fine as long as nothing like KiwiFlare is standing in the way
    /// </summary>
    public Func<CancellationToken, Task<string>>? TicketProvider { get; set; }
    /// <summary>
    /// Called when a 203 comes back in place of what was asked for (the WebSocket upgrade included), or a 401 saying
    /// challenge_required in answer to a POST, which is how KiwiFlare / Tartarus says it wants a challenge solved
    /// before it lets anything through. Solve it and return the
    /// cookies that prove it (ttrs_clearance), they go in the jar and whatever got the 203 is tried again. Throw if it
    /// can't be solved. Leave null and the client has no way past the challenge, it'll just keep retrying
    /// </summary>
    public Func<CancellationToken, Task<Dictionary<string, string>>>? ChallengeSolver { get; set; }
    /// <summary>Path of the forum's ticket route relative to <see cref="ForumBaseUri"/></summary>
    public string TicketPath { get; set; } = "/ephyra-chat/ticket";
    /// <summary>Path of the forum's principal lookup relative to <see cref="ForumBaseUri"/></summary>
    public string WhoisPath { get; set; } = "/ephyra-chat/whois.json";
    /// <summary>Name of the CSRF form field the ticket route expects</summary>
    public string CsrfField { get; set; } = "_xfToken";
    /// <summary>How often to ping the chat host. Web client does it every 30 seconds</summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>
    /// How long to wait after a ping before the connection is considered dead. Anything the host sends in that time
    /// counts, it doesn't have to be the pong
    /// </summary>
    public TimeSpan PongTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan HttpTimeout { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>
    /// How long edits and deletes wait for the chat host to acknowledge them before giving up. Also the longest a
    /// message will wait for its turn to be sent while the client is backing off from a rate limit
    /// </summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(15);
    /// <summary>
    /// Smallest gap left between two messages, and between two edits/deletes (the host limits those separately, so
    /// each has its own gap). The host's rate limits aren't published, so the client works them out: the gap doubles
    /// every time the host says rate_limited and creeps back down to this once it's gone a while without saying it
    /// </summary>
    public TimeSpan MinCommandInterval { get; set; } = TimeSpan.FromMilliseconds(100);
    /// <summary>The widest the gap between sends is allowed to get</summary>
    public TimeSpan MaxCommandInterval { get; set; } = TimeSpan.FromSeconds(3);
}
