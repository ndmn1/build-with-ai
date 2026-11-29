using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// Rejects any query parameter not on the action's allow-list with a 400 naming it (FR-026, research R17).
/// Runs before model binding validation, so an unknown parameter is reported even if others are invalid.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AllowedQueryParametersAttribute : ActionFilterAttribute
{
    private readonly HashSet<string> _allowed;

    public AllowedQueryParametersAttribute(params string[] names)
    {
        _allowed = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

        // Before [ApiController]'s invalid-model-state filter (order -2000).
        Order = -3000;
    }

    public IReadOnlyCollection<string> Names => _allowed;

    public override void OnActionExecuting(ActionExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var unknown = context.HttpContext.Request.Query.Keys.Where(k => !_allowed.Contains(k)).ToList();
        if (unknown.Count == 0)
        {
            return;
        }

        var errors = new ModelStateDictionary();
        foreach (var name in unknown)
        {
            errors.AddModelError(name, $"Unknown query parameter '{name}'. Allowed: {string.Join(", ", _allowed)}.");
        }

        var factory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        var problem = factory.CreateValidationProblemDetails(
            context.HttpContext,
            errors,
            StatusCodes.Status400BadRequest,
            detail: "See the errors property for details.");
        context.Result = new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentTypes = { "application/problem+json" },
        };
    }
}
