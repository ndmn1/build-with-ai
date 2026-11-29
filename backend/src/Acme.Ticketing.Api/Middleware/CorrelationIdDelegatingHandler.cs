using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Api.Middleware;

/// <summary>
/// Forwards the current request's correlation ID on every outbound <see cref="HttpClient"/> call
/// (FR-008). Registered for all clients through <c>ConfigureHttpClientDefaults</c>.
/// </summary>
public sealed class CorrelationIdDelegatingHandler(IHttpContextAccessor httpContextAccessor) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var correlationId = httpContextAccessor.HttpContext?.RequestServices.GetService<ICorrelationContext>()?.CorrelationId;
        if (!string.IsNullOrEmpty(correlationId) && !request.Headers.Contains(CorrelationIdMiddleware.HeaderName))
        {
            request.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, correlationId);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
