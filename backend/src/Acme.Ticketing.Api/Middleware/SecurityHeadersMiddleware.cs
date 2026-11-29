namespace Acme.Ticketing.Api.Middleware;

/// <summary>
/// Sets <c>X-Content-Type-Options: nosniff</c> on every response and <c>Cache-Control: no-store</c> on
/// every <c>/api</c> response (API-13, research R15). The headers are written in
/// <see cref="HttpResponse.OnStarting(Func{Task})"/>, which runs after the exception handler has cleared
/// the headers and set its own cache header, so error responses get them too.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                headers.CacheControl = "no-store";
                headers.Remove("Pragma");
                headers.Remove("Expires");
            }

            return Task.CompletedTask;
        });

        return next(context);
    }
}
