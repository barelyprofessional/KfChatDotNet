# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

KfChatDotNet is a C# .NET 10.0 chat bot for KiwiFarms chat (Ephyra-Chat, which replaced Sneedchat) with extensive third-party integrations. The solution consists of these projects:

- **EphyraChatClient**: Client library for Ephyra-Chat, the current KiwiFarms chat. This is what the bot uses
- **KfChatDotNetWsClient**: Legacy WebSocket client library for Sneedchat. No longer referenced by the bot
- **KickWsClient**: WebSocket client library for Kick platform integration
- **KfChatDotNetBot**: Main bot application with command handling and service integrations

## Build and Development Commands

```bash
# Build the entire solution
dotnet build

# Build in Release mode
dotnet build -c Release

# Run the bot
dotnet run --project KfChatDotNetBot

# Clean build artifacts
dotnet clean

# Restore NuGet packages
dotnet restore
```

## Database Management

The bot uses Entity Framework Core with SQLite (`db.sqlite`).

```bash
# Add a new migration (from solution root)
dotnet ef migrations add <MigrationName> --project KfChatDotNetBot

# Update database to latest migration
dotnet ef database update --project KfChatDotNetBot

# Remove the last migration
dotnet ef migrations remove --project KfChatDotNetBot

# View migration SQL
dotnet ef migrations script --project KfChatDotNetBot
```

Migrations run automatically on startup via `Program.cs`.

## Architecture

### Message Flow

1. **EphyraClient** ([EphyraChatClient/EphyraClient.cs](EphyraChatClient/EphyraClient.cs), public API in [EphyraClient.Api.cs](EphyraChatClient/EphyraClient.Api.cs)): WebSocket connection and event emission
   - Connects to `{KiwiFarms.ChatEndpoint}/v1/connect` using raw `ClientWebSocket` (no Websocket.Client)
   - Looks after itself: reconnects with backoff, pings, rejoins rooms from the last sequence seen (nothing missed or duplicated)
   - When the chat host refuses the session (401 on upgrade, close 4001/4003) it gets a ticket via `TicketProvider` and swaps it for an `ephyra_chat_session` cookie
   - Parses frames and emits typed events one at a time on a dedicated dispatcher thread, so handlers may block
   - Users are identified by principal UUID only. Rooms are UUIDs (`KiwiFarms.RoomUuid`)
   - Edits/deletes need the message's current state sequence. The client tracks it and `EditMessageAsync`/`DeleteMessageAsync` wait for the host's acknowledgement
   - Paces what it sends (`CommandPacer`, one for posts and one for edits/deletes). On `rate_limited` it backs off (1s, 2s, 4s... up to 30s) and widens the gap between sends, then resends the edit/delete itself. `EditMessageAsync`/`DeleteMessageAsync` return `RateLimited` if the host is still refusing when the command timeout runs out
   - Edits to one message that pile up are coalesced: only the newest is sent, the rest return `Superseded`
   - Close 4010 `protocol_errors` (kicked for too many errors) is waited out and reconnected from, any other 4010 is final
   - Side rooms are Ephyra's private rooms: a direct chat between two people ("pair", what whispers turned into) or a group. `OpenDirectRoomAsync`/`OpenSideRoomAsync` open one (and leave it subscribed), `UnsubscribeRoomAsync` stops listening without leaving, `LeaveRoomAsync` on a side room ends the membership. `GetSideRoom` has who's in one, `GetSideRoomsAsync` lists them all over REST. `OnSideRoomChanged` fires for every side room of ours whether subscribed or not, `OnSideRoomEvent` for member/title/owner changes in subscribed ones
   - With `FollowSideRooms` on (the bot turns it on unless `KiwiFarms.SideRoomsEnabled` is false) the client subscribes to a side room the moment somebody posts in it, from just before that message, so it arrives through `OnMessagePosted` as `Recovered` rather than buried in history. Quiet ones are unsubscribed again after `SideRoomIdleTimeout`
   - `MainRoomUuid` (from the config) is the room that's home, for announcing things from wherever
   - A featured stream sits where the MOTD does (featuring one takes the pin down and vice versa): `SetStreamAsync`, `GetStream`, `OnStreamChanged`, `SetStreamWatchingAsync`
   - Moderation is only exposed, the bot doesn't use it: `SanctionAsync`/`LiftSanctionAsync` (a sanction's UUID is the `OperationUuid` of the result) and `OnSanction`
   - The MOTD is one of the room's messages pinned to the top. `SetMotdAsync` pins one (null takes it down), `GetMotd` has the current one and `OnMotdChanged` fires when it changes. The bot's `!admin motd <message uuid|clear>` uses it
   - `OnPrincipalChanged` fires when somebody's name, avatar or badges change (`principal_changed` frame)

2. **ChatBot** ([KfChatDotNetBot/ChatBot.cs](KfChatDotNetBot/ChatBot.cs)): Core bot orchestration
   - Subscribes to EphyraClient events
   - Maps chat principals to forum users (`ResolveUser`): forum ID from the avatar URL, falling back to the forum's whois endpoint, stored in `Users.PrincipalUuid`
   - Manages sent message tracking and auto-deletion
   - Listens to the main room (`ChatBot.RoomUuid`, also `KfClient.MainRoomUuid`) and to the direct and group chats it's in. `BotCommandMessageModel.RoomType` says which sort a message came from (`Public`, `Group`, `Direct`)
   - Replies go back to where the command was invoked without the command doing anything: `BotCommands` sets an ambient reply room (`ChatBot.ReplyIn`, an `AsyncLocal`) around each command and `SendChatMessageAsync` uses it when no `roomUuid` is passed. Pass `roomUuid: botInstance.RoomUuid` to announce something in the main room from a command invoked privately. The ambient room sticks to tasks a command starts, so a loop that outlives the command and talks to the main room has to name it
   - Coordinates with BotServices for external integrations

3. **BotCommands** ([KfChatDotNetBot/Services/BotCommands.cs](KfChatDotNetBot/Services/BotCommands.cs)): Command routing
   - Uses reflection to discover all ICommand implementations
   - Matches incoming messages against command regex patterns. Only what the author wrote counts: anything inside `[quote]` is stripped first (`EphyraBbCode.StripQuotes`), which is what `BotCommandMessageModel.MessageRawHtmlDecoded` holds
   - Enforces rate limits, permissions, timeouts and `SupportedRoomTypes` (a command that doesn't support the room type the message came from is skipped silently)
   - Filters based on user rights and Kasino bans/exclusions

4. **ICommand Implementations** ([KfChatDotNetBot/Commands/](KfChatDotNetBot/Commands/)): Individual command handlers
   - Each command defines regex patterns for matching
   - Commands specify required user rights and rate limits
   - Commands can be marked with attributes (NoPrefixRequired, KasinoCommand, WagerCommand, AllowAdditionalMatches)

### Command System

All commands implement `ICommand` interface:
- `Patterns`: List of regex patterns for command matching
- `HelpText`: Help text shown to users (null to hide from help)
- `RequiredRight`: Minimum user permission level
- `Timeout`: Command execution timeout
- `RateLimitOptions`: Rate limiting configuration
- `SupportedRoomTypes`: `[Flags]` of `Public`, `Group`, `Direct`. Has a default (`All`, value 0) so most commands don't declare it. Games the whole room plays together and anything that only makes sense in public declare `SupportedRoomTypes.Public`
- `RunCommand()`: Async method that executes the command

Command attributes:
- `[NoPrefixRequired]`: Command matches without requiring `!` prefix
- `[AllowAdditionalMatches]`: Continue processing after this command matches
- `[KasinoCommand]`: Requires Kasino to be enabled, enforces bans
- `[WagerCommand]`: Enforces self-exclusions for gambling addicts

### Settings System

Settings are stored in the database (not config files) via `SettingsProvider`:
- `SettingsProvider.GetValueAsync(key)` - Get a single setting
- `SettingsProvider.GetMultipleValuesAsync(keys)` - Get multiple settings efficiently
- `SettingsProvider.SetValueAsync(key, value)` - Update a setting
- Built-in keys defined in `BuiltIn.Keys` static class
- Migration from legacy `config.json` happens automatically on startup

### Service Integrations

**BotServices** ([KfChatDotNetBot/Services/BotServices.cs](KfChatDotNetBot/Services/BotServices.cs)) initializes and manages connections to external services:
- Discord: Message relaying and bot presence
- Twitch: Stream status monitoring and GraphQL API
- Kick: WebSocket connection for stream events
- Gambling sites: Rainbet, Shuffle, Howlgg, Chipsgg, Clashgg, BetBolt, Yeet
- Stream platforms: DLive, PeerTube, Owncast, YouTube
- Kasino: Internal gambling system with rain, mines, limbo, coinflip

Each service is implemented as a separate class in [KfChatDotNetBot/Services/](KfChatDotNetBot/Services/).

### Message Tracking

`ChatBot.SendChatMessage()` and `ChatBot.SendChatMessageAsync()` return a `SentMessageTrackerModel`:
- Tracks message status (WaitingForResponse, ResponseReceived, Lost, NotSending)
- Provides message ID for editing/deletion
- Measures round-trip delay
- Supports auto-deletion after a specified TimeSpan
- Handles message replay after disconnection

### Database Schema

The `ApplicationDbContext` manages these entities:
- `Users`: KiwiFarms users with permissions
- `Gamblers`: Kasino users with balance and stats
- `Transactions`: Kasino transaction history
- `Wagers`: Active and historical bets
- `Exclusions`: Self-exclusion periods
- `Perks`: Gambler perks (e.g., reduced house edge)
- `Settings`: Bot configuration
- `Images`: Uploaded image metadata
- `UsersWhoWere`: User activity timestamps (join/part/message)
- Various third-party service data tables (HowlggBets, RainbetBets, etc.)

## Important Patterns

### Async/Await Conventions

The codebase has inconsistent async patterns:
- Some methods expose both sync and async versions (e.g., `SendChatMessage()` and `SendChatMessageAsync()`)
- `Disconnect()` is intentionally synchronous with a separate `DisconnectAsync()` method
- Avoid changing existing sync/async signatures without careful consideration

### Length Limits

Sneedchat enforced a 1023-byte message limit. Ephyra's only known hard limit is 16KB for the whole frame, the bot still defaults to 2048 bytes:
- `SendChatMessage()` accepts `LengthLimitBehavior` enum: TruncateNicely, TruncateExactly, RefuseToSend, DoNothing
- Use `string.Utf8LengthBytes()` extension method to check length
- Use `string.TruncateBytes(limit)` extension method to truncate safely

### Session Management

The bot handles KiwiFarms authentication via cookies:
- `KfTokenService` manages forum login, KiwiFlare and cookie refresh
- The chat host has its own session cookie (`ephyra_chat_session`). When it's refused, EphyraClient calls the bot's ticket provider (`ChatBot.GetChatTicketAsync` -> `KfTokenService.GetChatTicketAsync`) which logs in if needed and POSTs to `/ephyra-chat/ticket`
- The chat host sits behind KiwiFlare too. A 203 to the WebSocket upgrade (or the chat's REST calls) makes EphyraClient call the bot's challenge solver (`ChatBot.SolveChatChallengeAsync` -> `KfTokenService.SolveChallengeAsync`) and retry with the clearance cookie it returns
- Requests with a body (POSTs) that run into KiwiFlare get a 401 `{"error":"challenge_required"}` with `WWW-Authenticate: Tartarus` rather than the 203 page. `EphyraChallenge.IsChallengeAsync` recognises both
- `KiwiFlare` gets its challenge from `GET /.ttrs/challenge` (falling back to the front page) and does the proof of work with SHA-256 or Argon2id, whichever the page asks for (`Services/Argon2id.cs`, checked against the site's own worker). A 403 when handing the answer in (`KiwiFlareRefusedException`) is final, it isn't retried
- Cookies (including the chat session) are persisted to the database
- `KfTokenService.WhoisAsync` resolves a principal UUID to a forum user via `/ephyra-chat/whois.json`

## Common Tasks

### Adding a New Command

1. Create a new class in `KfChatDotNetBot/Commands/` that implements `ICommand`
2. Define regex patterns in the `Patterns` property
3. Implement `RunCommand()` method with command logic
4. Set `RequiredRight`, `Timeout`, `RateLimitOptions`, and `HelpText`. Add `SupportedRoomTypes` if the command shouldn't be usable from direct or group chats
5. Add attributes if needed: `[NoPrefixRequired]`, `[KasinoCommand]`, etc.
6. The command will be auto-discovered via reflection on next startup

### Adding a New Service Integration

1. Create a new class in `KfChatDotNetBot/Services/`
2. Add initialization method to `BotServices.InitializeServices()`
3. Add corresponding settings keys to `BuiltIn.Keys`
4. If the service needs WebSocket or periodic tasks, follow existing patterns (PeriodicTimer, WebsocketClient)

### Modifying the Database Schema

1. Update the relevant `DbModel` class in `KfChatDotNetBot/Models/DbModels/`
2. Add/update the `DbSet` property in `ApplicationDbContext.cs`
3. Generate a migration: `dotnet ef migrations add <Name> --project KfChatDotNetBot`
4. Migration runs automatically on next bot startup

### Sending Messages to Chat

```csharp
// Synchronous
var tracker = _bot.SendChatMessage("Hello!");

// Asynchronous
var tracker = await _bot.SendChatMessageAsync("Hello!");

// Auto-delete after 5 seconds
await _bot.SendChatMessageAsync("Temporary message", autoDeleteAfter: TimeSpan.FromSeconds(5));

// From a command invoked in a direct or group chat: the above all reply in that chat. To tell the main room instead
await _bot.SendChatMessageAsync("Announcement", roomUuid: _bot.RoomUuid);

// Direct message somebody (opens the 1:1 chat with them if there isn't one). Takes a principal UUID, or a forum ID
// which it looks the principal UUID up for
await _bot.SendDirectMessageAsync(message.Author.PrincipalUuid, "Psst");
await _bot.SendDirectMessageAsync(user.KfId, "Psst");

// Wait for the message to be echoed by the server
if (await _bot.WaitForChatMessageAsync(tracker, TimeSpan.FromSeconds(10)))
{
    // Message was successfully sent, tracker.ChatMessageId is now available
}
```

## Dependencies

Key NuGet packages:
- `Websocket.Client`: WebSocket client used throughout
- `Microsoft.EntityFrameworkCore.Sqlite`: Database ORM
- `NLog`: Logging framework
- `Humanizer.Core`: Human-readable text formatting
- `SixLabors.ImageSharp`: Image manipulation for meme generation
- `StackExchange.Redis`: Redis caching
- `FlareSolverrSharp`: Cloudflare bypass
- `HtmlAgilityPack`: HTML parsing
- `Nerdbank.GitVersioning`: Automatic versioning from git tags

## Testing

There are currently no automated tests in this repository. Manual testing is performed by running the bot.

## Logging

NLog configuration is in `KfChatDotNetBot/NLog.config`. The bot logs extensively:
- Debug: Detailed packet information, message processing steps
- Info: User joins/parts, sent messages, state changes
- Error: Exceptions, disconnections, failed operations

## Code Style Notes

- The codebase uses explicit null checks and nullable reference types
- Extensive use of LINQ for data queries
- Some deliberately provocative comments and language (see Program.cs license header)
- Privacy is explicitly not a concern - data is logged freely
- Performance optimizations include "BUY MORE RAM" philosophy (unlimited message tracking)
