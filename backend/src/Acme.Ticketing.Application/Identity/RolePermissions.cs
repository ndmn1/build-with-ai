using System.Collections.Frozen;

namespace Acme.Ticketing.Application.Identity;

/// <summary>
/// The FR-110 / FR-220 role → permission table: the only place it exists (data-model.md "Identity model", research
/// R27, R38).
/// </summary>
public static class RolePermissions
{
    private static readonly FrozenDictionary<string, string[]> Table = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Roles.OrganizerAdmin] =
        [
            Permissions.EventsRead, Permissions.EventsWrite, Permissions.AuditRead,
            Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
        ],
        [Roles.EventManager] =
        [
            Permissions.EventsRead, Permissions.EventsWrite,
            Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
        ],
        [Roles.DoorStaff] = [Permissions.EventsRead, Permissions.VenuesRead, Permissions.TicketTypesRead],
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
