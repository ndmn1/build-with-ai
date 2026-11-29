using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Api.Middleware;

/// <summary>Scoped holder of the current request's correlation ID, set by <see cref="CorrelationIdMiddleware"/>.</summary>
public sealed class CorrelationContext : ICorrelationContext
{
    public string CorrelationId { get; set; } = string.Empty;
}
