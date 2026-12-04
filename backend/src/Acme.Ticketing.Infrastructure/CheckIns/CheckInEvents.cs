using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Domain.CheckIns;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.CheckIns;

/// <summary>
/// Writes what the check-in code reports as source-generated log messages (OBS-01, feature 006 research R91). Parameters are
/// the reason, the event id and the masked 4-character code prefix: never the full code, a buyer or a body (FR-523). The
/// correlation ID comes from the logging scope.
/// </summary>
public sealed partial class CheckInEvents(ILogger<CheckInEvents> logger) : ICheckInEvents
{
    public void Refused(CheckInRefusalReason reason, Guid eventId, string maskedCode) =>
        LogRefused(logger, reason, eventId, maskedCode);

    [LoggerMessage(EventId = 6001, Level = LogLevel.Information, Message = "CheckInRefused: {Reason} at event {EventId} for code {MaskedCode}")]
    private static partial void LogRefused(ILogger logger, CheckInRefusalReason reason, Guid eventId, string maskedCode);
}
