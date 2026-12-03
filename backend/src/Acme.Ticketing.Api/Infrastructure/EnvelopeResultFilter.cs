using Acme.Ticketing.Application.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// Wraps every 2xx object result in <see cref="Envelope{T}"/> in one place, so actions return plain
/// models (API-05, research R10). A <see cref="IPagedResult"/> becomes <c>data = items</c> with paging
/// in <c>meta</c>, plus its <see cref="IPagedResult.Extra"/> values (research R47). 204s, non-object results,
/// ProblemDetails and existing envelopes are left alone.
/// </summary>
public sealed class EnvelopeResultFilter : IResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Result is not ObjectResult { Value: { } value } result)
        {
            return;
        }

        var status = result.StatusCode ?? StatusCodes.Status200OK;
        if (status is < 200 or > 299 || value is ProblemDetails || IsEnvelope(value.GetType()))
        {
            return;
        }

        result.Value = value is IPagedResult page
            ? new Envelope<object>(
                page.Items,
                new EnvelopeMeta
                {
                    Page = page.Page,
                    PageSize = page.PageSize,
                    TotalCount = page.TotalCount,
                    TotalPages = page.TotalPages,
                    Extra = page.Extra is { Count: > 0 } extra ? new Dictionary<string, object>(extra, StringComparer.Ordinal) : null,
                })
            : new Envelope<object>(value, EnvelopeMeta.Empty);

        // The declared type described the unwrapped model; let the formatter use the envelope's type.
        result.DeclaredType = null;
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }

    private static bool IsEnvelope(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Envelope<>);
}
