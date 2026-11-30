namespace Acme.Ticketing.Application.Identity;

/// <summary>
/// The named permissions operations require (SEC-02, FR-111). Each is also the name of the authorization
/// policy that checks it. New operations reuse these or add a constant here.
/// </summary>
public static class Permissions
{
    public const string EventsRead = "events:read";

    public const string EventsWrite = "events:write";

    public const string AuditRead = "audit:read";

    public static IReadOnlyList<string> All { get; } = [EventsRead, EventsWrite, AuditRead];
}
