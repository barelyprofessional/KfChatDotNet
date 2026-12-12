namespace KfChatDotNetBot.Models;

public class BotCommandMessageModel
{
    /// <summary>
    /// Author of the message
    /// </summary>
    public required UserModel Author { get; set; }
    /// <summary>
    /// Message rendered into HTML
    /// </summary>
    public required string Message { get; set; }
    /// <summary>
    /// Original message with BBCode intact. No longer HTML-encoded as Ephyra sends the real thing.
    /// Mentions are flattened from [user=uuid]Name[/user] to @Name, same as <see cref="MessageRawHtmlDecoded"/>.
    /// Includes anything the author quoted, so don't go looking for commands or their arguments in here
    /// </summary>
    public required string MessageRaw { get; set; }
    /// <summary>
    /// Date and time the message was sent
    /// </summary>
    public required DateTimeOffset MessageDate { get; set; }
    /// <summary>
    /// What the author wrote themselves: the message with BBCode intact and mentions flattened from
    /// [user=uuid]Name[/user] to @Name, but with everything inside [quote] tags taken out.
    /// This is what command patterns get matched against. Empty if the message was nothing but a quote
    /// </summary>
    public required string MessageRawHtmlDecoded { get; set; }
    /// <summary>
    /// Chat UUID reference to the message
    /// </summary>
    public string? MessageUuid { get; set; }
    /// <summary>
    /// When the message was edited (null if never edited)
    /// </summary>
    public DateTimeOffset? MessageEditDate { get; set; }
    /// <summary>
    /// UUID of the room where this message was received. Replies sent while the command is running go back here
    /// without having to say so. For the bot's main room, wherever you are, see ChatBot.RoomUuid
    /// </summary>
    public string? RoomUuid { get; set; }
    /// <summary>
    /// What sort of room that is: the public one, a group chat or a direct chat with the author
    /// </summary>
    public RoomType RoomType { get; set; } = RoomType.Public;
    /// <summary>
    /// Message exactly as the chat sent it, [user=uuid]Name[/user] mentions and all
    /// </summary>
    public string? MessageBbCode { get; set; }
    /// <summary>
    /// Principal UUIDs of everyone mentioned in the message
    /// </summary>
    public List<string> MentionedPrincipalUuids { get; set; } = [];
}