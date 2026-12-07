using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Operations;

/// <summary>One line per write: the operator's OS user name, the command and a count. Never a payload or a contact detail.</summary>
internal static partial class OperationsLog
{
    [LoggerMessage(EventId = 7001, Level = LogLevel.Information, Message = "Operator {Operator} ran {Command}: {Count} row(s) changed")]
    public static partial void Write(ILogger logger, string @operator, string command, int count);

    [LoggerMessage(EventId = 7002, Level = LogLevel.Information, Message = "Operator {Operator} ran {Command} on {Target}: {Count} row(s) changed")]
    public static partial void WriteOne(ILogger logger, string @operator, string command, Guid target, int count);
}
