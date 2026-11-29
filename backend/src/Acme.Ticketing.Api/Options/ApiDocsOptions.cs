namespace Acme.Ticketing.Api.Options;

/// <summary>
/// Settings section <c>ApiDocs</c>. The OpenAPI document and Swagger UI are always on in Development
/// and only on elsewhere when <see cref="Enabled"/> is true (API-03, FR-018).
/// </summary>
public sealed class ApiDocsOptions
{
    public const string SectionName = "ApiDocs";

    public bool Enabled { get; set; }
}
