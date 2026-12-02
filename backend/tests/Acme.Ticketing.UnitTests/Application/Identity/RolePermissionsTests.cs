using Acme.Ticketing.Application.Identity;

namespace Acme.Ticketing.UnitTests.Application.Identity;

/// <summary>data-model.md "Identity model" (002) and "Identity model (changes)" (003): the role → permission table, its only copy.</summary>
public sealed class RolePermissionsTests
{
    [Fact]
    public void Organizer_admin_has_every_permission()
    {
        RolePermissions.For([Roles.OrganizerAdmin]).ShouldBe(
            [
                Permissions.EventsRead, Permissions.EventsWrite, Permissions.AuditRead,
                Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void Event_manager_reads_and_writes_events_venues_and_ticket_types_but_not_the_audit_trail()
    {
        RolePermissions.For([Roles.EventManager]).ShouldBe(
            [
                Permissions.EventsRead, Permissions.EventsWrite,
                Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void Door_staff_only_read_events_venues_and_ticket_types()
    {
        RolePermissions.For([Roles.DoorStaff])
            .ShouldBe([Permissions.EventsRead, Permissions.VenuesRead, Permissions.TicketTypesRead], ignoreOrder: true);
    }

    [Theory]
    [InlineData(Roles.OrganizerAdmin, true, true, true, true)]
    [InlineData(Roles.EventManager, true, true, true, true)]
    [InlineData(Roles.DoorStaff, true, false, true, false)]
    public void Fr_220_venue_and_ticket_type_columns(string role, bool venuesRead, bool venuesWrite, bool ticketTypesRead, bool ticketTypesWrite)
    {
        var permissions = RolePermissions.For([role]);

        permissions.Contains(Permissions.VenuesRead).ShouldBe(venuesRead);
        permissions.Contains(Permissions.VenuesWrite).ShouldBe(venuesWrite);
        permissions.Contains(Permissions.TicketTypesRead).ShouldBe(ticketTypesRead);
        permissions.Contains(Permissions.TicketTypesWrite).ShouldBe(ticketTypesWrite);
    }

    [Theory]
    [InlineData(Roles.OrganizerAdmin, true, true, true)]
    [InlineData(Roles.EventManager, true, true, false)]
    [InlineData(Roles.DoorStaff, true, false, false)]
    public void Feature_002_columns_are_unchanged(string role, bool eventsRead, bool eventsWrite, bool auditRead)
    {
        var permissions = RolePermissions.For([role]);

        permissions.Contains(Permissions.EventsRead).ShouldBe(eventsRead);
        permissions.Contains(Permissions.EventsWrite).ShouldBe(eventsWrite);
        permissions.Contains(Permissions.AuditRead).ShouldBe(auditRead);
    }

    [Fact]
    public void Several_roles_give_the_union_of_their_permissions()
    {
        RolePermissions.For([Roles.DoorStaff, Roles.EventManager]).ShouldBe(
            [
                Permissions.EventsRead, Permissions.EventsWrite,
                Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void Unknown_roles_are_ignored()
    {
        RolePermissions.For(["guest", Roles.DoorStaff, "admin"])
            .ShouldBe([Permissions.EventsRead, Permissions.VenuesRead, Permissions.TicketTypesRead], ignoreOrder: true);
    }

    [Theory]
    [InlineData("guest")]
    [InlineData("Organizer-Admin")]
    [InlineData("organizer_admin")]
    [InlineData("")]
    public void No_recognised_role_gives_no_permission(string role)
    {
        RolePermissions.For([role]).ShouldBeEmpty();
    }

    [Fact]
    public void No_role_gives_no_permission()
    {
        RolePermissions.For([]).ShouldBeEmpty();
    }

    [Fact]
    public void Every_role_and_permission_is_listed()
    {
        Roles.All.ShouldBe([Roles.OrganizerAdmin, Roles.EventManager, Roles.DoorStaff], ignoreOrder: true);
        Permissions.All.ShouldBe(
            [
                Permissions.EventsRead, Permissions.EventsWrite, Permissions.AuditRead,
                Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
            ],
            ignoreOrder: true);
        Permissions.EventsRead.ShouldBe("events:read");
        Permissions.EventsWrite.ShouldBe("events:write");
        Permissions.AuditRead.ShouldBe("audit:read");
        Permissions.VenuesRead.ShouldBe("venues:read");
        Permissions.VenuesWrite.ShouldBe("venues:write");
        Permissions.TicketTypesRead.ShouldBe("ticket-types:read");
        Permissions.TicketTypesWrite.ShouldBe("ticket-types:write");
    }

    [Fact]
    public void Null_roles_are_refused()
    {
        Should.Throw<ArgumentNullException>(() => RolePermissions.For(null!));
    }
}
