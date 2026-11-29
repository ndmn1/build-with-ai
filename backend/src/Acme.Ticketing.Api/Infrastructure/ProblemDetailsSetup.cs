using System.Diagnostics;
using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// Every ProblemDetails the service writes, whichever component creates it (exception handler,
/// <c>[ApiController]</c> client errors, status code pages, validation), carries <c>traceId</c> and
/// <c>correlationId</c> (API-06).
/// </summary>
public static class ProblemDetailsSetup
{
    public const string TraceIdKey = "traceId";

    public const string CorrelationIdKey = "correlationId";

    public static IServiceCollection AddApiProblemDetails(this IServiceCollection services) =>
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            problem.Instance ??= context.HttpContext.Request.Path;
            problem.Extensions[TraceIdKey] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
            var correlation = context.HttpContext.RequestServices.GetService<ICorrelationContext>();
            if (!string.IsNullOrEmpty(correlation?.CorrelationId))
            {
                problem.Extensions[CorrelationIdKey] = correlation.CorrelationId;
            }
        });
}
