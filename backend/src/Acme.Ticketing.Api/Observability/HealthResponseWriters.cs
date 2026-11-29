using System.Text.Json;
using Acme.Ticketing.Api.Options;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Observability;

/// <summary>
/// Health responses (OBS-04, contracts/common-http.md "Health"): plain status text for everyone, and a
/// JSON body with each check's status, duration and error only for callers inside
/// <c>HealthChecks:InternalNetworks</c>.
/// </summary>
public static class HealthResponseWriters
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(report);

        var options = context.RequestServices.GetRequiredService<IOptions<HealthChecksOptions>>().Value;
        if (!options.IsInternal(context.Connection.RemoteIpAddress))
        {
            context.Response.ContentType = "text/plain; charset=utf-8";
            return context.Response.WriteAsync(report.Status.ToString(), context.RequestAborted);
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        var body = new
        {
            status = report.Status.ToString(),
            totalDurationMs = report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.ToDictionary(
                e => e.Key,
                e => new
                {
                    status = e.Value.Status.ToString(),
                    durationMs = e.Value.Duration.TotalMilliseconds,
                    error = e.Value.Exception?.Message ?? (e.Value.Status == HealthStatus.Healthy ? null : e.Value.Description),
                }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body, JsonOptions), context.RequestAborted);
    }
}
