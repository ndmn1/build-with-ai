using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// The 400 for requests that fail before validation runs: malformed or empty JSON, a timestamp without
/// an offset, a query value of the wrong type (contracts/common-http.md "Model-binding errors").
/// JSON paths become camelCase field names (<c>$.startsAt</c> → <c>startsAt</c>), argument-level errors are
/// reported under <c>body</c>, and the framework's "the request field is required" message is dropped.
/// </summary>
public static class ModelBindingProblemFactory
{
    public const string BodyKey = "body";

    public static IActionResult Create(ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var argumentNames = context.ActionDescriptor.Parameters
            .Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var errors = new ModelStateDictionary();
        foreach (var (key, entry) in context.ModelState)
        {
            if (entry.Errors.Count == 0)
            {
                continue;
            }

            var isArgumentLevel = key.Length == 0 || key == "$" || argumentNames.Contains(key);
            var field = isArgumentLevel ? BodyKey : FieldNames.ToCamelCase(StripArgumentPrefix(key, argumentNames));
            foreach (var error in entry.Errors)
            {
                if (isArgumentLevel && IsRequiredArgumentMessage(error.ErrorMessage))
                {
                    continue;
                }

                errors.AddModelError(field, CleanMessage(error));
            }
        }

        if (errors.ErrorCount == 0)
        {
            errors.AddModelError(BodyKey, "A valid JSON request body is required.");
        }

        var factory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        var problem = factory.CreateValidationProblemDetails(
            context.HttpContext,
            errors,
            StatusCodes.Status400BadRequest,
            detail: "See the errors property for details.");
        return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
    }

    private static string StripArgumentPrefix(string key, HashSet<string> argumentNames)
    {
        var dot = key.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && argumentNames.Contains(key[..dot]) ? key[(dot + 1)..] : key;
    }

    private static bool IsRequiredArgumentMessage(string message) =>
        message.EndsWith("field is required.", StringComparison.Ordinal);

    private static string CleanMessage(ModelError error)
    {
        var message = string.IsNullOrEmpty(error.ErrorMessage) ? error.Exception?.Message ?? string.Empty : error.ErrorMessage;
        if (message.Contains("could not be converted", StringComparison.Ordinal))
        {
            return "The value is not valid.";
        }

        // System.Text.Json appends "Path: $ | LineNumber: 0 | BytePositionInLine: 5." to syntax errors.
        var pathInfo = message.IndexOf(" Path: ", StringComparison.Ordinal);
        return pathInfo > 0 ? message[..pathInfo] : message;
    }
}
