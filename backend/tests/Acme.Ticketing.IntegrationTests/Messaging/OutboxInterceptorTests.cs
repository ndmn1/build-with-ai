using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.Infrastructure.Persistence.Interceptors;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using DomainEvent = Acme.Ticketing.Domain.Events.Event;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>
/// Research R113 and data-model.md <c>outbox_messages</c>: the save interceptor turns every pending domain event into one outbox row in the
/// same save (actor, correlation, tenant, payload), loses it with a failed or rolled back save, only clears the list while messaging is
/// off, never rewrites business content of an existing row and runs after the audit interceptor. The relay is not running here
/// (<c>WorkersEnabled=false</c>), so rows stay unpublished and can be read.
/// </summary>
public sealed class OutboxInterceptorTests : IAsyncLifetime
{
    private readonly ApiFactory _on;
    private readonly ApiFactory _off;
    private HttpClient _admin = null!;
    private HttpClient _adminOff = null!;

    public OutboxInterceptorTests()
    {
        _on = new ApiFactory(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = MessagingTestHelpers.MemorySettings(workers: false) });
        _off = _on.CreateCopy(new Dictionary<string, string?> { ["Messaging:Enabled"] = "false" });
    }

    public async ValueTask InitializeAsync()
    {
        _admin = _on.CreateClient(TestTokens.DefaultAdmin());
        _adminOff = _off.CreateClient(TestTokens.DefaultAdmin());
        await _on.ResetDatabaseAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        _adminOff.Dispose();
        await _off.DisposeAsync();
        await _on.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private static object ChangeTitle(JsonNode stored, string title, long version) => new
    {
        title,
        description = stored["description"]?.GetValue<string>(),
        startsAt = stored["startsAt"]!.GetValue<string>(),
        endsAt = stored["endsAt"]!.GetValue<string>(),
        version,
    };

    private async Task<JsonNode> CreateEventAsync(HttpClient client)
    {
        var start = DateTimeOffset.UtcNow.AddDays(30);
        var response = await client.PostAsJsonAsync("/api/v1/events", new { title = "Jazz", description = "Live", startsAt = start, endsAt = start.AddHours(3) }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["data"]!;
    }

    [Fact]
    public async Task A_saved_change_with_a_pending_event_adds_one_row_in_the_same_save_with_actor_correlation_tenant_and_payload()
    {
        var stored = await CreateEventAsync(_admin);
        var id = stored["id"]!.GetValue<Guid>();
        (await MessagingTestHelpers.OutboxAsync(_on.ConnectionString)).ShouldBeEmpty("creating an event raises nothing");

        var response = await _admin.PutAsJsonAsync($"/api/v1/events/{id}", ChangeTitle(stored, "Jazz Night", 1), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var row = (await MessagingTestHelpers.OutboxAsync(_on.ConnectionString)).ShouldHaveSingleItem();
        row.Type.ShouldBe("event.changed");
        row.Version.ShouldBe(1);
        row.TenantId.ShouldBe(TestData.OrganizerA);
        row.CorrelationId.ShouldBe(response.Headers.GetValues("X-Correlation-ID").Single());
        row.PublishedAt.ShouldBeNull();
        row.Attempts.ShouldBe(0);
        row.OccurredAt.ShouldBeInRange(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        Encoding.UTF8.GetByteCount(row.Payload).ShouldBeLessThanOrEqualTo(8192);
        var data = JsonNode.Parse(row.Payload)!;
        data["eventId"]!.GetValue<Guid>().ShouldBe(id);
        data["kinds"]!.AsArray().Select(k => k!.GetValue<string>()).ShouldBe(["title"]);
        data["changedBy"]!.GetValue<string>().ShouldBe("test-admin");

        // The same save wrote the audit record: the change, its audit record and its event are one transaction.
        (await TestData.ReadAuditRecordsAsync(_on.ConnectionString, id)).ShouldContain(a => a.Action == "event.updated");
    }

    [Fact]
    public async Task A_ticket_type_price_change_records_one_event_changed_with_the_price_kind()
    {
        var eventId = await TestData.InsertEventAsync(_on.ConnectionString);
        var typeId = await TestData.InsertTicketTypeAsync(_on.ConnectionString, eventId, price: 25m);

        var response = await _admin.PutAsJsonAsync(
            $"/api/v1/events/{eventId}/ticket-types/{typeId}",
            new { name = "General admission", description = (string?)null, price = 30m, currency = "EUR", quantity = 100, salesStartsAt = (DateTimeOffset?)null, salesEndsAt = (DateTimeOffset?)null, version = 1 },
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var row = (await MessagingTestHelpers.OutboxAsync(_on.ConnectionString)).ShouldHaveSingleItem();
        row.Type.ShouldBe("event.changed");
        row.TenantId.ShouldBe(TestData.OrganizerA);
        JsonNode.Parse(row.Payload)!["kinds"]!.AsArray().Select(k => k!.GetValue<string>()).ShouldBe(["price"]);
    }

    [Fact]
    public async Task A_failed_save_or_a_rollback_leaves_no_row()
    {
        var stored = await CreateEventAsync(_admin);
        var id = stored["id"]!.GetValue<Guid>();

        // 409 on a stale version: the save fails, the event is not recorded.
        var stale = await _admin.PutAsJsonAsync($"/api/v1/events/{id}", ChangeTitle(stored, "Stale", 7), TestContext.Current.CancellationToken);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await MessagingTestHelpers.OutboxAsync(_on.ConnectionString)).ShouldBeEmpty();

        // A save inside a transaction that is rolled back takes the row with it.
        await _on.Services.GetRequiredService<ITenantScopeFactory>().RunAsync(TestData.OrganizerA, "rollback-test", async provider =>
        {
            var db = provider.GetRequiredService<TicketingDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var entity = await db.Set<DomainEvent>().SingleAsync(e => e.Id == id);
            entity.Update("Rolled back", entity.Description, entity.StartsAt, entity.EndsAt, null, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
            return 0;
        });
        (await MessagingTestHelpers.OutboxAsync(_on.ConnectionString)).ShouldBeEmpty();
    }

    [Fact]
    public async Task With_messaging_off_the_pending_list_is_only_cleared_and_no_row_is_written_or_read()
    {
        var stored = await CreateEventAsync(_adminOff);
        var id = stored["id"]!.GetValue<Guid>();
        _off.Logs.Clear();

        var response = await _adminOff.PutAsJsonAsync($"/api/v1/events/{id}", ChangeTitle(stored, "Jazz Night", 1), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await MessagingTestHelpers.OutboxAsync(_off.ConnectionString)).ShouldBeEmpty();

        var pendingAfterSave = await _off.Services.GetRequiredService<ITenantScopeFactory>().RunAsync(TestData.OrganizerA, "off-test", async provider =>
        {
            var db = provider.GetRequiredService<TicketingDbContext>();
            var entity = await db.Set<DomainEvent>().SingleAsync(e => e.Id == id);
            entity.Update("Again", entity.Description, entity.StartsAt, entity.EndsAt, null, DateTimeOffset.UtcNow);
            ((IRaisesDomainEvents)entity).PendingDomainEvents.Count.ShouldBe(1);
            await db.SaveChangesAsync();
            return ((IRaisesDomainEvents)entity).PendingDomainEvents.Count;
        });
        pendingAfterSave.ShouldBe(0);
        (await MessagingTestHelpers.OutboxAsync(_off.ConnectionString)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_changed_type_or_payload_of_an_existing_row_is_not_saved_but_the_relay_columns_are()
    {
        var stored = await CreateEventAsync(_admin);
        await _admin.PutAsJsonAsync($"/api/v1/events/{stored["id"]!.GetValue<Guid>()}", ChangeTitle(stored, "Jazz Night", 1), TestContext.Current.CancellationToken);
        var original = (await MessagingTestHelpers.OutboxAsync(_on.ConnectionString)).ShouldHaveSingleItem();

        await using (var db = PostgresFixture.CreateDbContext(_on.ConnectionString, Guid.Empty))
        {
            var tracked = await db.OutboxMessages.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).SingleAsync(m => m.Id == original.Id);
            tracked.Type = "order.paid";
            tracked.Payload = "{}";
            tracked.TenantId = TestData.OrganizerB;
            tracked.PublishedAt = DateTimeOffset.UtcNow;
            tracked.Attempts = 3;
            await db.SaveChangesAsync();
        }

        var after = (await MessagingTestHelpers.OutboxAsync(_on.ConnectionString)).ShouldHaveSingleItem();
        after.Type.ShouldBe(original.Type);
        after.Payload.ShouldBe(original.Payload);
        after.TenantId.ShouldBe(original.TenantId);
        after.PublishedAt.ShouldNotBeNull();
        after.Attempts.ShouldBe(3);
    }

    [Fact]
    public void The_interceptor_runs_after_the_audit_interceptor()
    {
        using var scope = _on.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        var interceptors = db.GetService<IDbContextOptions>().Extensions
            .OfType<CoreOptionsExtension>().Single().Interceptors!
            .Select(i => i.GetType()).ToList();

        interceptors.IndexOf(typeof(OutboxInterceptor)).ShouldBeGreaterThan(interceptors.IndexOf(typeof(AuditTrailInterceptor)));
        interceptors.ShouldContain(typeof(OutboxInterceptor));
    }
}
