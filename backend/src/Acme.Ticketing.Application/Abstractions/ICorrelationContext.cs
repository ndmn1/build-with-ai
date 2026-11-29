namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// The correlation ID of the current request (<c>X-Correlation-ID</c>, OBS-02). Future message
/// publishers and outbound clients forward this value.
/// </summary>
public interface ICorrelationContext
{
    string CorrelationId { get; }
}
