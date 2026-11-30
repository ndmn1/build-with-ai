using Acme.Ticketing.Application.Identity;

namespace Acme.Ticketing.UnitTests.Application.Identity;

/// <summary>data-model.md "Identity model": the FR-110 role → permission table, its only copy.</summary>
public sealed class RolePermissionsTests
{
    [Fact]
    public void Organizer_admin_has_every_permission()
    {
        RolePermissions.For([Roles.OrganizerAdmin])
            .ShouldBe([Permissions.EventsRead, Permissions.EventsWrite, Permissions.AuditRead], ignoreOrder: true);
    }

    [Fact]
    public void Event_manager_reads_and_writes_events_but_not_the_audit_trail()
    {
        RolePermissions.For([Roles.EventManager])
            .ShouldBe([Permissions.EventsRead, Permissions.EventsWrite], ignoreOrder: true);
    }

    [Fact]
    public void Door_staff_only_read_events()
    {
        RolePermissions.For([Roles.DoorStaff]).ShouldBe([Permissions.EventsRead]);
    }

    [Fact]
    public void Several_roles_give_the_union_of_their_permissions()
    {
        RolePermissions.For([Roles.DoorStaff, Roles.EventManager])
            .ShouldBe([Permissions.EventsRead, Permissions.EventsWrite], ignoreOrder: true);
    }

    [Fact]
    public void Unknown_roles_are_ignored()
    {
        RolePermissions.For(["guest", Roles.DoorStaff, "admin"]).ShouldBe([Permissions.EventsRead]);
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
        Permissions.All.ShouldBe([Permissions.EventsRead, Permissions.EventsWrite, Permissions.AuditRead], ignoreOrder: true);
        Permissions.EventsRead.ShouldBe("events:read");
        Permissions.EventsWrite.ShouldBe("events:write");
        Permissions.AuditRead.ShouldBe("audit:read");
    }

    [Fact]
    public void Null_roles_are_refused()
    {
        Should.Throw<ArgumentNullException>(() => RolePermissions.For(null!));
    }
}
