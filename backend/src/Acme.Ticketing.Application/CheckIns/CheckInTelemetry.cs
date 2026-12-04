using System.Diagnostics.Metrics;
using Acme.Ticketing.Domain.CheckIns;

namespace Acme.Ticketing.Application.CheckIns;

/// <summary>
/// The meter <c>Acme.Ticketing.CheckIns</c> with the counter <c>checkins</c> (feature 006 research R91, OBS-05). Its only tag is
/// <c>result</c>: <c>admitted</c> or the refusal reason. Never a tenant, ticket, buyer or code, so cardinality stays tiny and
/// nothing personal can leak.
/// </summary>
public sealed class CheckInTelemetry : IDisposable
{
    public const string MeterName = "Acme.Ticketing.CheckIns";

    public const string CounterName = "checkins";

    public const string Admitted = "admitted";

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _checkIns;

    public CheckInTelemetry()
    {
        _checkIns = _meter.CreateCounter<long>(CounterName, description: "Check-in scans by result");
    }

    public void RecordAdmitted() => _checkIns.Add(1, new KeyValuePair<string, object?>("result", Admitted));

    public void RecordRefused(CheckInRefusalReason reason) =>
        _checkIns.Add(1, new KeyValuePair<string, object?>("result", ResultOf(reason)));

    /// <summary>The tag value of a refusal: the problem type's last segment.</summary>
    public static string ResultOf(CheckInRefusalReason reason) => reason switch
    {
        CheckInRefusalReason.CodeNotRecognized => "ticket-code-not-recognized",
        CheckInRefusalReason.NotOpen => "check-in-not-open",
        CheckInRefusalReason.WrongEvent => "ticket-for-different-event",
        CheckInRefusalReason.AlreadyCheckedIn => "ticket-already-checked-in",
        CheckInRefusalReason.TicketVoid => "ticket-void",
        _ => "unknown",
    };

    public void Dispose() => _meter.Dispose();
}
