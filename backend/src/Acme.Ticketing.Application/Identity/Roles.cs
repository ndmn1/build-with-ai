namespace Acme.Ticketing.Application.Identity;

/// <summary>
/// The role names the identity provider puts in the credential (FR-110). They are the contract with the
/// provider and are documented in the README; their permissions are in <see cref="RolePermissions"/>.
/// </summary>
public static class Roles
{
    public const string OrganizerAdmin = "organizer-admin";

    public const string EventManager = "event-manager";

    public const string DoorStaff = "door-staff";

    /// <summary>A buyer of tickets: may only place, pay, cancel and see their own orders (FR-322, research R52).</summary>
    public const string Attendee = "attendee";

    public static IReadOnlyList<string> All { get; } = [OrganizerAdmin, EventManager, DoorStaff, Attendee];
}
