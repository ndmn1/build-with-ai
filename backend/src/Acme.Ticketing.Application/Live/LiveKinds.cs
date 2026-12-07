using Acme.Ticketing.Application.Identity;

namespace Acme.Ticketing.Application.Live;

/// <summary>One kind of live update and the permission that is needed to receive it.</summary>
public sealed record LiveKind(string Name, string Permission);

/// <summary>
/// The single table of update kinds and the permission each one needs (feature 012 contracts/live-hub.md, FR-1224). Group membership is
/// computed from it for the roles of the validated token; nothing else decides who receives what, so a new permission never adds a kind
/// without a line here. Group names are built here, on the server, from the validated tenant: never from client input.
/// </summary>
public static class LiveKinds
{
    public const string Connected = "connected";

    public const string Availability = "availability";

    public const string Orders = "orders";

    public const string CheckIns = "check-ins";

    public const string EventChanges = "event-changes";

    public const string Resync = "resync";

    /// <summary>The kinds that carry data, with their permission.</summary>
    public static IReadOnlyList<LiveKind> All { get; } =
    [
        new(Availability, Permissions.TicketTypesRead),
        new(Orders, Permissions.OrdersRead),
        new(CheckIns, Permissions.CheckInsRead),
        new(EventChanges, Permissions.EventsWrite),
    ];

    /// <summary>The kind names a holder of <paramref name="permissions"/> may receive, in table order.</summary>
    public static IReadOnlyList<string> For(IReadOnlySet<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return [.. All.Where(k => permissions.Contains(k.Permission)).Select(k => k.Name)];
    }

    /// <summary>The kind names the <paramref name="roles"/> may receive, through the one role table.</summary>
    public static IReadOnlyList<string> ForRoles(IEnumerable<string> roles) => For(RolePermissions.For(roles));

    /// <summary>True for a name of the table.</summary>
    public static bool IsKind(string? kind) => All.Any(k => string.Equals(k.Name, kind, StringComparison.Ordinal));

    /// <summary>The group of <paramref name="kind"/> in one organizer: <c>t:&lt;tenant&gt;:&lt;kind&gt;</c>.</summary>
    public static string Group(Guid tenantId, string kind) => $"t:{tenantId:D}:{kind}";

    /// <summary>The group every connection of the organizer joins, used for <c>resync</c>.</summary>
    public static string AllGroup(Guid tenantId) => Group(tenantId, "all");
}
