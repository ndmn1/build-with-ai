using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Live;

namespace Acme.Ticketing.UnitTests.Application.Live;

/// <summary>The one table of update kinds and permissions (contracts/live-hub.md, FR-1224).</summary>
public sealed class LiveKindsTests
{
    [Fact]
    public void The_table_names_four_kinds_and_their_permissions()
    {
        LiveKinds.All.Select(k => (k.Name, k.Permission)).ShouldBe(
        [
            ("availability", Permissions.TicketTypesRead),
            ("orders", Permissions.OrdersRead),
            ("check-ins", Permissions.CheckInsRead),
            ("event-changes", Permissions.EventsWrite),
        ]);
    }

    [Theory]
    [InlineData(Roles.OrganizerAdmin, new[] { "availability", "orders", "check-ins", "event-changes" })]
    [InlineData(Roles.EventManager, new[] { "availability", "orders", "check-ins", "event-changes" })]
    [InlineData(Roles.DoorStaff, new[] { "availability", "check-ins" })]
    [InlineData(Roles.Attendee, new string[0])]
    public void Each_role_gets_exactly_the_kinds_of_the_role_table(string role, string[] expected) =>
        LiveKinds.ForRoles([role]).ShouldBe(expected);

    [Fact]
    public void An_unknown_role_and_no_role_get_no_kind()
    {
        LiveKinds.ForRoles(["nobody"]).ShouldBeEmpty();
        LiveKinds.ForRoles([]).ShouldBeEmpty();
    }

    [Fact]
    public void Kinds_come_only_from_the_table_so_a_permission_without_a_line_adds_nothing()
    {
        // Every permission in the system, held at once: the kinds are still exactly the table's four.
        var everything = Permissions.All.ToHashSet(StringComparer.Ordinal);

        LiveKinds.For(everything).ShouldBe(LiveKinds.All.Select(k => k.Name));
        LiveKinds.For(new HashSet<string>()).ShouldBeEmpty();
    }

    [Fact]
    public void Group_names_are_built_from_the_tenant_and_the_kind_only()
    {
        var tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");

        LiveKinds.Group(tenant, LiveKinds.CheckIns).ShouldBe("t:0193f1d2-0000-7000-8000-000000000001:check-ins");
        LiveKinds.AllGroup(tenant).ShouldBe("t:0193f1d2-0000-7000-8000-000000000001:all");
    }
}
