using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Source-generated log messages of the messaging relay and consumers (contracts/telemetry.md, OBS-01). Repeating warnings are rate limited by
/// the caller. No message takes the connection string, a payload, a name, an address or a ticket code as a parameter, so none can be logged
/// by accident.
/// </summary>
internal static partial class MessagingLog
{
    [LoggerMessage(EventId = 6010, Level = LogLevel.Information, Message = "Messaging is on, provider {Provider}; workers {Workers}")]
    public static partial void Enabled(ILogger logger, string provider, bool workers);

    [LoggerMessage(EventId = 6011, Level = LogLevel.Information, Message = "Messaging workers are off on this copy (Messaging:WorkersEnabled is false): no relay and no consumers run here")]
    public static partial void WorkersDisabled(ILogger logger);

    [LoggerMessage(EventId = 6012, Level = LogLevel.Information, Message = "Event {Type} {MessageId} published")]
    public static partial void Published(ILogger logger, string type, Guid messageId);

    [LoggerMessage(EventId = 6013, Level = LogLevel.Warning, Message = "Outbox publish failed {Reason}; broker unreachable or refusing, events wait in the outbox ({Pending} pending), {Suppressed} similar not logged")]
    public static partial void PublishFailed(ILogger logger, string reason, int pending, int suppressed);

    [LoggerMessage(EventId = 6014, Level = LogLevel.Warning, Message = "Messaging circuit opened after {Failures} consecutive failures for {OpenSeconds} s")]
    public static partial void CircuitOpened(ILogger logger, int failures, int openSeconds);

    [LoggerMessage(EventId = 6015, Level = LogLevel.Warning, Message = "Messaging circuit closed")]
    public static partial void CircuitClosed(ILogger logger);

    [LoggerMessage(EventId = 6016, Level = LogLevel.Warning, Message = "Outbox relay cycle failed {ExceptionType}, {Suppressed} similar not logged")]
    public static partial void RelayCycleFailed(ILogger logger, string exceptionType, int suppressed);

    [LoggerMessage(EventId = 6017, Level = LogLevel.Warning, Message = "Replay of message {MessageId} skipped: the outbox row no longer exists")]
    public static partial void ReplayRowMissing(ILogger logger, Guid messageId);

    [LoggerMessage(EventId = 6018, Level = LogLevel.Information, Message = "Dead event {MessageId} replayed to consumer {Consumer}")]
    public static partial void Replayed(ILogger logger, Guid messageId, string consumer);

    [LoggerMessage(EventId = 6020, Level = LogLevel.Information, Message = "Consumer {Consumer} subscribed to {TypeCount} event types")]
    public static partial void ConsumerStarted(ILogger logger, string consumer, int typeCount);

    [LoggerMessage(EventId = 6021, Level = LogLevel.Warning, Message = "Consumer {Consumer} is registered twice; the second registration is ignored")]
    public static partial void ConsumerDuplicate(ILogger logger, string consumer);

    [LoggerMessage(EventId = 6022, Level = LogLevel.Warning, Message = "Consumer {Consumer} failed {MessageId} attempt {Attempt}; retry in {Delay}")]
    public static partial void ConsumerRetry(ILogger logger, string consumer, Guid messageId, int attempt, TimeSpan delay);

    [LoggerMessage(EventId = 6023, Level = LogLevel.Error, Message = "Consumer {Consumer} set {MessageId} aside as dead: {Reason}")]
    public static partial void ConsumerDead(ILogger logger, string consumer, Guid messageId, string reason);

    [LoggerMessage(EventId = 6024, Level = LogLevel.Debug, Message = "Delivery {Consumer} {MessageId} acknowledged")]
    public static partial void ConsumerAck(ILogger logger, string consumer, Guid messageId);
}
