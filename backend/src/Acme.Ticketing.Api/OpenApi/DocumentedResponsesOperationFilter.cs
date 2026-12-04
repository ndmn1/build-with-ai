using System.Globalization;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Acme.Ticketing.Api.OpenApi;

/// <summary>Applies every <see cref="DocumentedResponseAttribute"/> of an operation; runs after the shared response filters.</summary>
public sealed class DocumentedResponsesOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        foreach (var documented in context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<DocumentedResponseAttribute>())
        {
            var key = documented.Status.ToString(CultureInfo.InvariantCulture);
            if (operation.Responses is not null && operation.Responses.TryGetValue(key, out var response) && response is OpenApiResponse concrete)
            {
                concrete.Description = documented.Description;
            }
        }
    }
}
