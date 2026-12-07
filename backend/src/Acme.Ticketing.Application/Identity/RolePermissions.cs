using System.Collections.Frozen;

namespace Acme.Ticketing.Application.Identity;

/// <summary>
/// The FR-110 / FR-220 / FR-322 role → permission table: the only place it exists (data-model.md "Identity model", research
/// R27, R38, R52). The attendee role has no feature 001–003 permission.
/// </summary>
public static class RolePermissions
{
    private static readonly FrozenDictionary<string, string[]> Table = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Roles.OrganizerAdmin] =
        [
            Permissions.EventsRead, Permissions.EventsWrite, Permissions.AuditRead,
            Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
            Permissions.OrdersRead, Permissions.OrdersRefund,
            Permissions.CheckInsWrite, Permissions.CheckInsRead,
            Permissions.NotificationsRead, Permissions.NotificationsManage,
        ],
        [Roles.EventManager] =
        [
            Permissions.EventsRead, Permissions.EventsWrite,
            Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
            Permissions.OrdersRead,
            Permissions.CheckInsRead,
        ],
        [Roles.DoorStaff] =
        [
            Permissions.EventsRead, Permissions.VenuesRead, Permissions.TicketTypesRead,
            Permissions.CheckInsWrite, Permissions.CheckInsRead,
        ],
        [Roles.Attendee] = [Permissions.OrdersBuy],
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// The union of the permissions of <paramref name="roles"/>. Role names match exactly; unknown roles are
    /// ignored, so no recognised role gives no permission.
    /// </summary>
    public static IReadOnlySet<string> For(IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);

        var permissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            if (role is not null && Table.TryGetValue(role, out var granted))
            {
                permissions.UnionWith(granted);
            }
        }

        return permissions;
    }
}
