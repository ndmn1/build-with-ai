using Acme.Ticketing.Api.Options;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Middleware;

/// <summary>
/// Enforces the request body limit (API-13, FR-019, research R15). Runs after routing so an endpoint's
/// <c>[RequestSizeLimit]</c> / <c>[DisableRequestSizeLimit]</c> overrides <c>RequestLimits:MaxRequestBodySizeBytes</c>.
/// It sets the server's per-request limit when the server supports it (Kestrel enforces it while the body
/// is read) and rejects an oversize <c>Content-Length</c> up front with a 413, which also holds on servers
/// that ignore Kestrel limits, such as the in-memory test server.
/// </summary>
public sealed class RequestBodyLimitMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context, IOptions<RequestLimitsOptions> options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);

        var endpointLimit = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>();
        var limit = endpointLimit is null ? options.Value.MaxRequestBodySizeBytes : endpointLimit.MaxRequestBodySize;

        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = limit;
        }

        if (limit is { } max && context.Request.ContentLength > max)
        {
            throw new BadHttpRequestException(
                $"The request body is larger than the limit of {max} bytes.",
                StatusCodes.Status413PayloadTooLarge);
        }

        return next(context);
    }
}
