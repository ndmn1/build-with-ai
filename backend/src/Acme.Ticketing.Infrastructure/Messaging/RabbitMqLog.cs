using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Source-generated log messages of the RabbitMQ transport. No message takes the connection string or a payload as a parameter, so neither can
/// be logged by accident; exceptions are logged by type only (a client exception message can carry the broker address).
/// </summary>
internal static partial class RabbitMqLog
{
    [LoggerMessage(EventId = 6030, Level = LogLevel.Warning, Message = "RabbitMQ connection failed {ExceptionType}; events wait in the outbox until the broker is reachable, {Suppressed} similar not logged")]
    public static partial void ConnectFailed(ILogger logger, string exceptionType, int suppressed);

    [LoggerMessage(EventId = 6031, Level = LogLevel.Information, Message = "RabbitMQ connection established")]
    public static partial void Connected(ILogger logger);

    [LoggerMessage(EventId = 6032, Level = LogLevel.Warning, Message = "RabbitMQ connection lost; the client recovers it automatically")]
    public static partial void ConnectionLost(ILogger logger);

    [LoggerMessage(EventId = 6033, Level = LogLevel.Information, Message = "RabbitMQ connection recovered")]
    public static partial void Recovered(ILogger logger);

    [LoggerMessage(EventId = 6034, Level = LogLevel.Error, Message = "RabbitMQ queue {Queue} exists with other arguments than this service declares; it is used as it is and must be reviewed by an operator")]
    public static partial void QueueMismatch(ILogger logger, string queue);

    [LoggerMessage(EventId = 6035, Level = LogLevel.Error, Message = "RabbitMQ declaration of {Object} failed {ExceptionType}; the service keeps running and the outbox keeps events")]
    public static partial void DeclareFailed(ILogger logger, string @object, string exceptionType);

    [LoggerMessage(EventId = 6036, Level = LogLevel.Warning, Message = "Consumer {Consumer} could not start on RabbitMQ {ExceptionType}; trying again, {Suppressed} similar not logged")]
    public static partial void SubscribeFailed(ILogger logger, string consumer, string exceptionType, int suppressed);

    [LoggerMessage(EventId = 6037, Level = LogLevel.Information, Message = "Consumer {Consumer} is consuming queue {Queue}")]
    public static partial void Consuming(ILogger logger, string consumer, string queue);

    [LoggerMessage(EventId = 6038, Level = LogLevel.Warning, Message = "Consumer {Consumer} could not answer delivery {MessageId} {ExceptionType}; the broker redelivers it")]
    public static partial void AnswerFailed(ILogger logger, string consumer, Guid messageId, string exceptionType);
}
