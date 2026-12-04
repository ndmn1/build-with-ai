using Acme.Ticketing.Domain.CheckIns;

namespace Acme.Ticketing.Application.CheckIns;

/// <summary>
/// What the check-in code reports to the operator (feature 006 research R91): a port, so Application stays free of the logging
/// framework. Infrastructure writes it as a source-generated log message (OBS-01). Parameters are the reason, the event id
/// and the masked 4-character code prefix: never the full code, a buyer or a body (FR-523).
/// </summary>
public interface ICheckInEvents
{
    /// <summary>A scan was refused (<c>CheckInRefused</c>, Information).</summary>
    void Refused(CheckInRefusalReason reason, Guid eventId, string maskedCode);
}
