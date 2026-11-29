using System.Diagnostics;
using Serilog.Context;

namespace Acme.Ticketing.Api.Middleware;

/// <summary>
/// First middleware in the pipeline (OBS-02, research R12). Uses the caller's <c>X-Correlation-ID</c>
/// when it is safe to log (at most 128 characters from <c>[A-Za-z0-9._:-]</c>), otherwise generates
/// one. The value goes into the log context, the current trace, the scoped
/// <see cref="CorrelationContext"/> and the response header.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Correlation-ID";

    public const string LogPropertyName = "CorrelationId";

    private const int MaxLength = 128;

    public async Task InvokeAsync(HttpContext context, CorrelationContext correlationContext)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(correlationContext);

        var incoming = context.Request.Headers[HeaderName].ToString();
        var correlationId = IsValid(incoming) ? incoming : Guid.CreateVersion7().ToString("N");

        correlationContext.CorrelationId = correlationId;
        Activity.Current?.SetTag("correlation.id", correlationId);
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty(LogPropertyName, correlationId))
        {
            await next(context);
        }
    }

    public static bool IsValid(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= MaxLength
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-');
}
