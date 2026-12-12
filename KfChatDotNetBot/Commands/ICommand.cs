using System.Text.RegularExpressions;
using KfChatDotNetBot.Models;
using KfChatDotNetBot.Models.DbModels;

namespace KfChatDotNetBot.Commands;

public interface ICommand
{
    List<Regex> Patterns { get; }
    // Set to null to disable help for a given command
    string? HelpText { get; }
    UserRight RequiredRight { get; }
    TimeSpan Timeout { get; }
    RateLimitOptionsModel? RateLimitOptions { get; }
    /// <summary>
    /// The sorts of room this command can be invoked from. Everywhere unless the command says otherwise, e.g.
    /// <c>public SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.Public;</c> for a game the whole room
    /// plays together, or <c>SupportedRoomTypes.Public | SupportedRoomTypes.Group</c>
    /// </summary>
    SupportedRoomTypes SupportedRoomTypes => SupportedRoomTypes.All;

    Task RunCommand(ChatBot botInstance, BotCommandMessageModel message, UserDbModel user, GroupCollection arguments, CancellationToken ctx);
}