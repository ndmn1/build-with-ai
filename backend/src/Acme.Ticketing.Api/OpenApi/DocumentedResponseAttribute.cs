namespace Acme.Ticketing.Api.OpenApi;

/// <summary>
/// Replaces the generic description of one shared error response of an operation with a specific one, for example the refusal
/// problem types of a check-in (API-03; contracts/check-ins-api.md "Refusals"). The response keeps its problem schema.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class DocumentedResponseAttribute(int status, string description) : Attribute
{
    public int Status { get; } = status;

    public string Description { get; } = description;
}
