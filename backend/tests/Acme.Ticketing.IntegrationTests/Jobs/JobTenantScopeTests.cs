using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>FR-409, constitution I04: every item runs in its own tenant, with the system as actor (T032).</summary>
public sealed class JobTenantScopeTests : JobTestBase
{
    [Fact]
    public async Task Orders_of_two_organizers_are_expired_each_in_its_own_tenant_with_its_own_audit_trail()
    {
        var (eventA, typeA) = await ArrangeEventAsync(TestData.OrganizerA);
        var (eventB, typeB) = await ArrangeEventAsync(TestData.OrganizerB);
        var a = await InsertAwaitingAsync(eventA, typeA, 30, TestData.OrganizerA);
        var b = await InsertAwaitingAsync(eventB, typeB, 30, TestData.OrganizerB);

        (await RunExpiryAsync()).Changed.ShouldBe(2);

        foreach (var (order, tenant) in new[] { (a, TestData.OrganizerA), (b, TestData.OrganizerB) })
        {
            var records = (await TestData.ReadAuditRecordsAsync(ConnectionString, order)).Where(r => r.Action == "order.expired").ToList();
            records.Count.ShouldBe(1);
            records[0].TenantId.ShouldBe(tenant);
            records[0].ActorId.ShouldBe("system");
        }

        (await CountAsync($"SELECT count(*) FROM audit_records WHERE action = 'order.expired' AND tenant_id = '{TestData.OrganizerA}'")).ShouldBe(1);
    }

    [Fact]
    public async Task The_job_leaves_no_tenant_or_actor_behind_after_a_run()
    {
        var (eventId, typeId) = await ArrangeEventAsync();
        await InsertAwaitingAsync(eventId, typeId, 30);
        await RunExpiryAsync();
        using var admin = Factory.CreateClient(TestTokens.DefaultAdmin());

        // A later request is scoped by its own token only.
        var response = await admin.GetAsync("/api/v1/orders", TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
    }
}
