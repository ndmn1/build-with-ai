using System.Globalization;
using Acme.Ticketing.Api.Idempotency;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Acme.Ticketing.Api.OpenApi;

/// <summary>
/// Documents the required <c>Idempotency-Key</c> header and its 409 and 422 responses on every <see cref="IdempotentAttribute"/>
/// operation (API-03, API-10; contracts/idempotency.md).
/// </summary>
public sealed class IdempotencyKeyOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        if (!context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<IdempotentAttribute>().Any())
        {
            return;
        }

        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = IdempotencyMiddleware.HeaderName,
            In = ParameterLocation.Header,
            Required = true,
            Description = "1 to 100 printable characters, new for each user action (for example a UUID). A repeated request "
                + "with the same key gets the stored response with `Idempotency-Replayed: true`; keys are kept for 24 hours.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = IdempotencyMiddleware.MaxKeyLength },
        });

        operation.Responses ??= [];
        var schema = context.SchemaGenerator.GenerateSchema(typeof(ProblemDetails), context.SchemaRepository);
        foreach (var (status, description) in new[]
        {
            (StatusCodes.Status409Conflict, "A request with this Idempotency-Key is still being processed, or the change conflicts with the current state."),
            (StatusCodes.Status422UnprocessableEntity, "This Idempotency-Key was already used for a different request."),
        })
        {
            operation.Responses[status.ToString(CultureInfo.InvariantCulture)] = new OpenApiResponse
            {
                Description = description,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/problem+json"] = new() { Schema = schema },
                },
            };
        }
    }
}
