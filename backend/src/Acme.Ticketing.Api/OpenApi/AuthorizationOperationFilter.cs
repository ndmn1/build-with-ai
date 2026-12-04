using System.Globalization;
using Acme.Ticketing.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Acme.Ticketing.Api.OpenApi;

/// <summary>
/// Applies the <c>Bearer</c> scheme to every operation without <c>[AllowAnonymous]</c>, documents its 401
/// and 403 ProblemDetails responses and names its permission in the description (FR-106, API-03, research R34).
/// </summary>
public sealed class AuthorizationOperationFilter : IOperationFilter
{
    private static readonly (int Status, string Description)[] RefusalResponses =
    [
        (StatusCodes.Status401Unauthorized, "No credential, or the credential is invalid or expired."),
        (StatusCodes.Status403Forbidden, "The caller lacks the permission, or the caller's organizer is unknown or suspended."),
    ];

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any())
        {
            return;
        }

        var permissions = metadata.OfType<IAuthorizeData>().Select(a => a.Policy).OfType<string>().Distinct()
            .Select(p => p == Permissions.CheckInsLookup ? "check-ins:write or check-ins:read" : p).ToList();
        if (permissions.Count > 0)
        {
            var requirement = $"Requires permission: {string.Join(", ", permissions)}.";
            operation.Description = string.IsNullOrWhiteSpace(operation.Description)
                ? requirement
                : $"{operation.Description}\n\n{requirement}";
        }

        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(SwaggerSetup.BearerSchemeName, context.Document)] = [],
        });

        operation.Responses ??= [];
        var schema = context.SchemaGenerator.GenerateSchema(typeof(ProblemDetails), context.SchemaRepository);
        foreach (var (status, description) in RefusalResponses)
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
