using Acme.Ticketing.Application.Identity;

namespace Acme.Ticketing.UnitTests.Application.Identity;

/// <summary>
/// data-model.md "Identity model" (002), "Identity model (changes)" (003) and the FR-322 columns (004, research R52): the
/// role → permission table, its only copy.
/// </summary>
public sealed class RolePermissionsTests
{
    [Fact]
    public void Organizer_admin_has_every_organizer_permission_but_not_buying()
    {
        RolePermissions.For([Roles.OrganizerAdmin]).ShouldBe(
            [
                Permissions.EventsRead, Permissions.EventsWrite, Permissions.AuditRead,
                Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
                Permissions.OrdersRead, Permissions.OrdersRefund,
                Permissions.CheckInsWrite, Permissions.CheckInsRead,
                Permissions.NotificationsRead, Permissions.NotificationsManage,
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void Event_manager_reads_and_writes_events_venues_and_ticket_types_and_reads_orders_but_not_the_audit_trail()
    {
        RolePermissions.For([Roles.EventManager]).ShouldBe(
            [
                Permissions.EventsRead, Permissions.EventsWrite,
                Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
                Permissions.OrdersRead,
                Permissions.CheckInsRead,
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void Door_staff_read_events_venues_and_ticket_types_and_check_attendees_in_and_view_check_ins()
    {
        RolePermissions.For([Roles.DoorStaff]).ShouldBe(
            [
                Permissions.EventsRead, Permissions.VenuesRead, Permissions.TicketTypesRead,
                Permissions.CheckInsWrite, Permissions.CheckInsRead,
            ],
            ignoreOrder: true);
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
        RolePermissions.For([Roles.DoorStaff, Roles.EventManager, Roles.Attendee]).ShouldBe(
            [
                Permissions.EventsRead, Permissions.EventsWrite,
                Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
                Permissions.OrdersRead, Permissions.OrdersBuy,
                Permissions.CheckInsWrite, Permissions.CheckInsRead,
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void Unknown_roles_are_ignored()
    {
        RolePermissions.For(["guest", Roles.DoorStaff, "admin"]).ShouldBe(RolePermissions.For([Roles.DoorStaff]), ignoreOrder: true);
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
        Roles.All.ShouldBe([Roles.OrganizerAdmin, Roles.EventManager, Roles.DoorStaff, Roles.Attendee], ignoreOrder: true);
        Roles.Attendee.ShouldBe("attendee");
        Permissions.All.ShouldBe(
            [
                Permissions.EventsRead, Permissions.EventsWrite, Permissions.AuditRead,
                Permissions.VenuesRead, Permissions.VenuesWrite, Permissions.TicketTypesRead, Permissions.TicketTypesWrite,
                Permissions.OrdersBuy, Permissions.OrdersRead, Permissions.OrdersRefund,
                Permissions.CheckInsWrite, Permissions.CheckInsRead,
                Permissions.NotificationsRead, Permissions.NotificationsManage,
            ],
            ignoreOrder: true);
        Permissions.NotificationsRead.ShouldBe("notifications:read");
        Permissions.NotificationsManage.ShouldBe("notifications:manage");
        Permissions.EventsRead.ShouldBe("events:read");
        Permissions.EventsWrite.ShouldBe("events:write");
        Permissions.AuditRead.ShouldBe("audit:read");
        Permissions.VenuesRead.ShouldBe("venues:read");
        Permissions.VenuesWrite.ShouldBe("venues:write");
        Permissions.TicketTypesRead.ShouldBe("ticket-types:read");
        Permissions.TicketTypesWrite.ShouldBe("ticket-types:write");
        Permissions.OrdersBuy.ShouldBe("orders:buy");
        Permissions.OrdersRead.ShouldBe("orders:read");
        Permissions.OrdersRefund.ShouldBe("orders:refund");
        Permissions.CheckInsWrite.ShouldBe("check-ins:write");
        Permissions.CheckInsRead.ShouldBe("check-ins:read");
    }

    /// <summary>Feature 006 FR-516 (contracts/permissions-and-audit.md "Role table"): who may check in and who may view.</summary>
    [Theory]
    [InlineData(Roles.OrganizerAdmin, true, true)]
    [InlineData(Roles.EventManager, false, true)]
    [InlineData(Roles.DoorStaff, true, true)]
    [InlineData(Roles.Attendee, false, false)]
    public void Fr_516_check_in_columns(string role, bool checkInsWrite, bool checkInsRead)
    {
        var permissions = RolePermissions.For([role]);

        permissions.Contains(Permissions.CheckInsWrite).ShouldBe(checkInsWrite);
        permissions.Contains(Permissions.CheckInsRead).ShouldBe(checkInsRead);
    }

    [Fact]
    public void Door_staff_gain_no_order_refund_or_write_permission()
    {
        var permissions = RolePermissions.For([Roles.DoorStaff]);

        permissions.ShouldNotContain(Permissions.OrdersRead);
        permissions.ShouldNotContain(Permissions.OrdersRefund);
        permissions.ShouldNotContain(Permissions.OrdersBuy);
        permissions.ShouldNotContain(Permissions.EventsWrite);
        permissions.ShouldNotContain(Permissions.VenuesWrite);
        permissions.ShouldNotContain(Permissions.TicketTypesWrite);
    }

    [Fact]
    public void The_lookup_policy_name_is_not_a_permission()
    {
        Permissions.CheckInsLookup.ShouldBe("check-ins:lookup");
        Permissions.All.ShouldNotContain(Permissions.CheckInsLookup);
        Roles.All.SelectMany(role => RolePermissions.For([role])).ShouldNotContain(Permissions.CheckInsLookup);
    }

    [Theory]
    [InlineData(Roles.OrganizerAdmin, false, true, true)]
    [InlineData(Roles.EventManager, false, true, false)]
    [InlineData(Roles.DoorStaff, false, false, false)]
    [InlineData(Roles.Attendee, true, false, false)]
    public void Fr_322_order_columns(string role, bool ordersBuy, bool ordersRead, bool ordersRefund)
    {
        var permissions = RolePermissions.For([role]);

        permissions.Contains(Permissions.OrdersBuy).ShouldBe(ordersBuy);
        permissions.Contains(Permissions.OrdersRead).ShouldBe(ordersRead);
        permissions.Contains(Permissions.OrdersRefund).ShouldBe(ordersRefund);
    }

    [Fact]
    public void Attendee_can_only_buy_and_has_no_feature_001_to_003_permission()
    {
        RolePermissions.For([Roles.Attendee]).ShouldBe([Permissions.OrdersBuy]);
    }

    [Fact]
    public void Null_roles_are_refused()
    {
        Should.Throw<ArgumentNullException>(() => RolePermissions.For(null!));
    }

    /// <summary>Feature 012 (plan.md "Points for review" 1): the notification permissions belong to organizer-admin only.</summary>
    [Theory]
    [InlineData(Roles.OrganizerAdmin, true)]
    [InlineData(Roles.EventManager, false)]
    [InlineData(Roles.DoorStaff, false)]
    [InlineData(Roles.Attendee, false)]
    public void Only_organizer_admin_holds_the_notification_permissions(string role, bool held)
    {
        var permissions = RolePermissions.For([role]);

        permissions.Contains(Permissions.NotificationsRead).ShouldBe(held);
        permissions.Contains(Permissions.NotificationsManage).ShouldBe(held);
    }

    [Fact]
    public void No_other_role_gains_or_loses_a_permission_and_admin_gains_exactly_the_two_new_ones()
    {
        RolePermissions.For([Roles.EventManager]).Count.ShouldBe(8);
        RolePermissions.For([Roles.DoorStaff]).Count.ShouldBe(5);
        RolePermissions.For([Roles.Attendee]).ShouldBe([Permissions.OrdersBuy]);
        RolePermissions.For([Roles.OrganizerAdmin]).Count.ShouldBe(13);
    }
}
