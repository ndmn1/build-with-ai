using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// Runs the FluentValidation validator of every action argument before the action (API-04, research R4)
/// and short-circuits with a 400 ValidationProblemDetails whose <c>errors</c> keys are camelCase.
/// A <c>*Request</c> argument without a registered validator is a programming error: it throws, so a
/// missing registration fails tests instead of silently skipping validation.
/// </summary>
public sealed class ValidationActionFilter(ProblemDetailsFactory problemDetailsFactory) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var errors = new ModelStateDictionary();
        foreach (var argument in context.ActionArguments.Values)
        {
            if (argument is null)
            {
                continue;
            }

            var argumentType = argument.GetType();
            var validatorType = typeof(IValidator<>).MakeGenericType(argumentType);
            if (context.HttpContext.RequestServices.GetService(validatorType) is IValidator validator)
            {
                var result = await validator.ValidateAsync(
                    new ValidationContext<object>(argument),
                    context.HttpContext.RequestAborted);
                foreach (var failure in result.Errors)
                {
                    errors.AddModelError(FieldNames.ToCamelCase(failure.PropertyName), failure.ErrorMessage);
                }
            }
            else if (argumentType.Name.EndsWith("Request", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"No validator is registered for {argumentType.FullName}. Add an AbstractValidator<{argumentType.Name}> to the Api assembly.");
            }
        }

        if (!errors.IsValid)
        {
            var problem = problemDetailsFactory.CreateValidationProblemDetails(
                context.HttpContext,
                errors,
                StatusCodes.Status400BadRequest,
                detail: "See the errors property for details.");
            context.Result = new ObjectResult(problem)
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ContentTypes = { "application/problem+json" },
            };
            return;
        }

        await next();
    }
}
