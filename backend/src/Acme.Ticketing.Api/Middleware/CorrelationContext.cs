using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Api.Middleware;

/// <summary>
/// Scoped holder of the current correlation ID. <see cref="CorrelationIdMiddleware"/> sets it for an HTTP
/// request; work outside a request (seeding) keeps the generated UUID v7, and a background job sets its run ID through
/// <see cref="ICorrelationContextWriter"/>, so every audit record has one (research R29, R80, OBS-02).
/// </summary>
public sealed class CorrelationContext : ICorrelationContext, ICorrelationContextWriter
{
    public string CorrelationId { get; set; } = Guid.CreateVersion7().ToString("N");

    /// <summary>Sets the ID for work outside a request, such as one item of a background job (research R80).</summary>
    public void Use(string correlationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(correlationId);
        CorrelationId = correlationId;
    }
}
