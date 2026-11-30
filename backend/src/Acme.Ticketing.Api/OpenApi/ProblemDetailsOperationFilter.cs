using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Acme.Ticketing.Api.OpenApi;

/// <summary>
/// Documents the shared error responses on every operation as <c>application/problem+json</c>
/// (API-03, API-06; contracts/common-http.md).
/// </summary>
public sealed class ProblemDetailsOperationFilter : IOperationFilter
{
    private static readonly (int Status, string Description, Type Schema)[] ErrorResponses =
    [
        (StatusCodes.Status400BadRequest, "The request is invalid; field errors are in `errors`.", typeof(ValidationProblemDetails)),
        (StatusCodes.Status404NotFound, "The resource or route was not found.", typeof(ProblemDetails)),
        (StatusCodes.Status405MethodNotAllowed, "The method is not allowed; see the Allow header.", typeof(ProblemDetails)),
        (StatusCodes.Status409Conflict, "The change conflicts with the current state (for example a stale version).", typeof(ProblemDetails)),
        (StatusCodes.Status413PayloadTooLarge, "The request body is over the limit.", typeof(ProblemDetails)),
        (StatusCodes.Status415UnsupportedMediaType, "The request content type is not supported.", typeof(ProblemDetails)),
        (StatusCodes.Status429TooManyRequests, "Too many requests; wait the number of seconds in the Retry-After header.", typeof(ProblemDetails)),
        (StatusCodes.Status500InternalServerError, "An unexpected error occurred.", typeof(ProblemDetails)),
        (StatusCodes.Status504GatewayTimeout, "The request took longer than the configured timeout.", typeof(ProblemDetails)),
    ];

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        operation.Responses ??= [];
        foreach (var (status, description, schemaType) in ErrorResponses)
        {
            var schema = context.SchemaGenerator.GenerateSchema(schemaType, context.SchemaRepository);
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
