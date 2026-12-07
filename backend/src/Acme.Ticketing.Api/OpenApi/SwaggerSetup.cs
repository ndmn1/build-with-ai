using Acme.Ticketing.Api.Options;
using Asp.Versioning.ApiExplorer;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Acme.Ticketing.Api.OpenApi;

/// <summary>
/// The published, code-first API contract (API-03, research R11): one OpenAPI document per API version,
/// Swagger UI at <c>/swagger</c> with a version drop-down, ProblemDetails error responses on every
/// operation and the <c>Bearer</c> scheme applied to every protected operation (feature 002, research R34).
/// Only served in Development or when <c>ApiDocs:Enabled=true</c>.
/// </summary>
public static class SwaggerSetup
{
    public const string BearerSchemeName = "Bearer";

    public static IServiceCollection AddApiDocs(this IServiceCollection services)
    {
        services.AddOptions<ApiDocsOptions>().BindConfiguration(ApiDocsOptions.SectionName);
        services.AddTransient<IConfigureOptions<SwaggerGenOptions>, ConfigureVersionedSwaggerDocs>();
        services.AddSwaggerGen(options =>
        {
            options.OperationFilter<ProblemDetailsOperationFilter>();
            options.OperationFilter<AuthorizationOperationFilter>();
            options.OperationFilter<IdempotencyKeyOperationFilter>();
            options.OperationFilter<DocumentedResponsesOperationFilter>();
            options.OperationFilter<NotificationExamplesOperationFilter>();
            options.CustomSchemaIds(SchemaId);
            options.SupportNonNullableReferenceTypes();
            options.AddSecurityDefinition(BearerSchemeName, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "JWT bearer token from the identity provider. Locally, create one with `dotnet user-jwts create` "
                    + "(see the README, \"Local credentials\") and paste it here without the `Bearer ` prefix.",
            });
        });
        return services;
    }

    public static WebApplication UseApiDocs(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var enabled = app.Environment.IsDevelopment()
            || app.Services.GetRequiredService<IOptions<ApiDocsOptions>>().Value.Enabled;
        if (!enabled)
        {
            return app;
        }

        app.UseSwagger();
        app.UseSwaggerUI(ui =>
        {
            // Keep a pasted token across page reloads, for local development only.
            if (app.Environment.IsDevelopment())
            {
                ui.EnablePersistAuthorization();
            }

            var provider = app.Services.GetRequiredService<IApiVersionDescriptionProvider>();
            foreach (var description in provider.ApiVersionDescriptions)
            {
                ui.SwaggerEndpoint($"/swagger/{description.GroupName}/swagger.json", description.GroupName.ToUpperInvariant());
            }
        });
        return app;
    }

    /// <summary><c>Envelope&lt;EventResponse&gt;</c> → <c>EventResponseEnvelope</c>; <c>Envelope&lt;IReadOnlyList&lt;EventResponse&gt;&gt;</c> → <c>EventResponseListEnvelope</c>.</summary>
    internal static string SchemaId(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.Name;
        }

        var name = type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)];
        var arguments = string.Concat(type.GetGenericArguments().Select(SchemaId));
        var isCollection = type.GetGenericTypeDefinition() is var definition
            && (definition == typeof(IReadOnlyList<>) || definition == typeof(IEnumerable<>)
                || definition == typeof(List<>) || definition == typeof(IList<>) || definition == typeof(IReadOnlyCollection<>));
        return isCollection ? $"{arguments}List" : $"{arguments}{name}";
    }

    private sealed class ConfigureVersionedSwaggerDocs(IApiVersionDescriptionProvider provider) : IConfigureOptions<SwaggerGenOptions>
    {
        public void Configure(SwaggerGenOptions options)
        {
            foreach (var description in provider.ApiVersionDescriptions)
            {
                options.SwaggerDoc(description.GroupName, new OpenApiInfo
                {
                    Title = "Acme Ticketing API",
                    Version = description.ApiVersion.ToString(),
                    Description = "Responses use the { data, meta } envelope; errors use ProblemDetails with traceId and correlationId."
                        + (description.IsDeprecated ? " This API version is deprecated." : string.Empty),
                });
            }
        }
    }
}
