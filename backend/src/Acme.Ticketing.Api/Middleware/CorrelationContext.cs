using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Api.Middleware;

/// <summary>
/// Scoped holder of the current correlation ID. <see cref="CorrelationIdMiddleware"/> sets it for an HTTP
/// request; work outside a request (seeding, future workers) keeps the generated UUID v7, so every audit
/// record has one (research R29, OBS-02).
/// </summary>
public sealed class CorrelationContext : ICorrelationContext
{
    public string CorrelationId { get; set; } = Guid.CreateVersion7().ToString("N");
}
