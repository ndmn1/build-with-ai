using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// Source-generated log messages of the notification dispatcher (contracts/telemetry.md, OBS-01). No message takes an address, a phone
/// number, a ticket code, a message body or a provider's text as a parameter, so none can be logged by accident (FR-1221). Repeating
/// warnings are rate limited by the caller.
/// </summary>
internal static partial class NotificationLog
{
    [LoggerMessage(EventId = 6030, Level = LogLevel.Information, Message = "Notifications are on, email provider {EmailProvider}, SMS provider {SmsProvider}; workers {Workers}")]
    public static partial void Enabled(ILogger logger, string emailProvider, string smsProvider, bool workers);

    [LoggerMessage(EventId = 6031, Level = LogLevel.Information, Message = "Notification workers are off on this copy (Messaging:WorkersEnabled is false): no dispatcher runs here and nothing is sent from this copy")]
    public static partial void WorkersDisabled(ILogger logger);

    [LoggerMessage(EventId = 6032, Level = LogLevel.Information, Message = "Notification pass: {Claimed} claimed, {Sent} sent, {Retried} to retry, {Failed} failed, {Released} released")]
    public static partial void Pass(ILogger logger, int claimed, int sent, int retried, int failed, int released);

    [LoggerMessage(EventId = 6033, Level = LogLevel.Warning, Message = "Notification pass left {Faulted} messages unfinished; their claims lapse and they are tried again, {Suppressed} similar not logged")]
    public static partial void PassFaulted(ILogger logger, int faulted, int suppressed);

    [LoggerMessage(EventId = 6034, Level = LogLevel.Warning, Message = "Notification dispatch cycle failed {ExceptionType}, {Suppressed} similar not logged")]
    public static partial void CycleFailed(ILogger logger, string exceptionType, int suppressed);

    [LoggerMessage(EventId = 6035, Level = LogLevel.Warning, Message = "Notification channel {Channel} breaker open for {OpenSeconds} s after {Failures} consecutive failures; messages wait")]
    public static partial void BreakerOpened(ILogger logger, string channel, int failures, int openSeconds);

    [LoggerMessage(EventId = 6036, Level = LogLevel.Information, Message = "Notification channel {Channel} breaker closed")]
    public static partial void BreakerClosed(ILogger logger, string channel);
}
