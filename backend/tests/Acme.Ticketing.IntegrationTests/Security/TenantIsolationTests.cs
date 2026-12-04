using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// US2 (FR-107–FR-109, FR-125, FR-128, SC-101): the organizer comes only from the verified credential, must be
/// on the organizer list and active, and another organizer's data behaves as if it did not exist.
/// </summary>
public sealed class TenantIsolationTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private HttpClient AdminA => ClientFor("ada", TestData.OrganizerA, [TestTokens.OrganizerAdmin]);

    private HttpClient AdminB => ClientFor("bob", TestData.OrganizerB, [TestTokens.OrganizerAdmin]);

    public static TheoryData<string> UnusableTenantClaims { get; } =
    [
        "none",
        "repeated",
        "empty",
        "not-a-guid",
        "empty-guid",
        "unknown",
        "suspended",
    ];

    [Fact]
    public async Task A_list_and_its_total_exclude_the_other_organizers_events()
    {
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, title: "A1");
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, title: "A2");
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, title: "B1");

        var listA = await ReadJsonAsync(await AdminA.GetAsync("/api/v1/events"));
        var listB = await ReadJsonAsync(await AdminB.GetAsync("/api/v1/events"));

        listA["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(2);
        listA["data"]!.AsArray().Select(e => e!["title"]!.GetValue<string>()).ShouldBe(["A1", "A2"], ignoreOrder: true);
        listB["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
        listB["data"]!.AsArray().Single()!["title"]!.GetValue<string>().ShouldBe("B1");
    }

    [Fact]
    public async Task Another_organizers_event_is_not_found_and_stays_unchanged()
    {
        var foreign = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, title: "B's event");
        var start = DateTimeOffset.UtcNow.AddDays(10);

        var get = await AdminA.GetAsync($"/api/v1/events/{foreign}");
        var put = await AdminA.PutAsJsonAsync($"/api/v1/events/{foreign}", new { title = "Hijacked", startsAt = start, endsAt = start.AddHours(1), version = 1 });
        var delete = await AdminA.DeleteAsync($"/api/v1/events/{foreign}");

        get.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        put.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        delete.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var row = await TestData.ReadEventAsync(Factory.ConnectionString, foreign);
        row!.Title.ShouldBe("B's event");
        row.Version.ShouldBe(1);
        row.IsDeleted.ShouldBeFalse();
        (await AdminB.GetAsync($"/api/v1/events/{foreign}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Organizer_ids_in_headers_query_and_body_are_ignored()
    {
        var start = DateTimeOffset.UtcNow.AddDays(10);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/events?tenantId={TestData.OrganizerB}")
        {
            Content = JsonContent.Create(new
            {
                title = "Mine",
                startsAt = start,
                endsAt = start.AddHours(1),
                tenantId = TestData.OrganizerB,
                organizerId = TestData.OrganizerB,
            }),
        };
        request.Headers.Add("X-Tenant-Id", TestData.OrganizerB.ToString());
        request.Headers.Add("X-Organizer-Id", TestData.OrganizerB.ToString());

        var response = await AdminA.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await ReadJsonAsync(response))["data"]!["id"]!.GetValue<Guid>();
        (await TestData.ReadEventAsync(Factory.ConnectionString, id))!.TenantId.ShouldBe(TestData.OrganizerA);
        (await AdminB.GetAsync($"/api/v1/events/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_list_with_another_organizers_id_in_header_and_query_still_shows_only_the_callers_events()
    {
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, title: "A1");
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, title: "B1");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Add("X-Tenant-Id", TestData.OrganizerB.ToString());

        var list = await ReadJsonAsync(await AdminA.SendAsync(request));

        list["data"]!.AsArray().Single()!["title"]!.GetValue<string>().ShouldBe("A1");
    }

    [Theory]
    [MemberData(nameof(UnusableTenantClaims))]
    public async Task An_unusable_organizer_gets_403_and_nothing_is_read_or_changed(string kind)
    {
        await TestData.InsertSuspendedOrganizerCAsync(Factory.ConnectionString);
        var existing = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TenantFor(kind), title: "Untouched");
        var client = ClientWithToken(TokenFor(kind));
        var start = DateTimeOffset.UtcNow.AddDays(10);

        var responses = new[]
        {
            await client.GetAsync("/api/v1/events"),
            await client.GetAsync($"/api/v1/events/{existing}"),
            await client.PostAsJsonAsync("/api/v1/events", new { title = "New", startsAt = start, endsAt = start.AddHours(1) }),
            await client.PutAsJsonAsync($"/api/v1/events/{existing}", new { title = "Changed", startsAt = start, endsAt = start.AddHours(1), version = 1 }),
            await client.DeleteAsync($"/api/v1/events/{existing}"),
        };

        foreach (var response in responses)
        {
            await ShouldBeForbiddenAsync(response);
        }

        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(1);
        var row = await TestData.ReadEventAsync(Factory.ConnectionString, existing);
        row!.Title.ShouldBe("Untouched");
        row.Version.ShouldBe(1);
        row.IsDeleted.ShouldBeFalse();
    }

    [Fact]
    public async Task Suspension_and_reactivation_apply_on_the_next_request_without_a_restart()
    {
        var mine = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, title: "Kept");
        var client = AdminA;
        (await client.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await TestData.SetOrganizerStatusAsync(Factory.ConnectionString, TestData.OrganizerA, "Suspended");
        await ShouldBeForbiddenAsync(await client.GetAsync("/api/v1/events"));
        await ShouldBeForbiddenAsync(await client.GetAsync($"/api/v1/events/{mine}"));

        await TestData.SetOrganizerStatusAsync(Factory.ConnectionString, TestData.OrganizerA, "Active");
        var list = await client.GetAsync("/api/v1/events");
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(list))["data"]!.AsArray().Single()!["title"]!.GetValue<string>().ShouldBe("Kept");
        (await TestData.ReadEventAsync(Factory.ConnectionString, mine))!.Version.ShouldBe(1);
    }

    [Fact]
    public async Task Another_organizers_venues_are_not_listed_found_changed_or_deleted()
    {
        var venueA = await TestData.InsertVenueAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, name: "A's hall");
        await TestData.InsertVenueAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, name: "B's hall");

        var listB = await ReadJsonAsync(await AdminB.GetAsync("/api/v1/venues"));
        var get = await AdminB.GetAsync($"/api/v1/venues/{venueA}");
        var put = await AdminB.PutAsJsonAsync($"/api/v1/venues/{venueA}", new
        {
            name = "Hijacked",
            addressLine1 = "Main St 1",
            city = "Berlin",
            country = "DE",
            timeZone = "Europe/Berlin",
            capacity = 1,
            version = 1,
        });
        var delete = await AdminB.DeleteAsync($"/api/v1/venues/{venueA}");

        listB["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
        listB["data"]!.AsArray().Single()!["name"]!.GetValue<string>().ShouldBe("B's hall");
        get.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        put.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        delete.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TestData.ReadVenueAsync(Factory.ConnectionString, venueA))!.Value.ShouldBe((500, 1L, "A's hall"));
    }

    [Fact]
    public async Task Another_organizers_events_ticket_types_are_not_reachable()
    {
        var eventA = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA);
        var ticketTypeA = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventA, tenantId: TestData.OrganizerA, quantity: 100);
        var route = $"/api/v1/events/{eventA}/ticket-types";
        var body = new { name = "Hijack", price = 1, currency = "EUR", quantity = 1, version = 1 };

        var responses = new[]
        {
            await AdminB.GetAsync(route),
            await AdminB.GetAsync($"{route}/{ticketTypeA}"),
            await AdminB.PostAsJsonAsync(route, body),
            await AdminB.PutAsJsonAsync($"{route}/{ticketTypeA}", body),
            await AdminB.DeleteAsync($"{route}/{ticketTypeA}"),
        };

        foreach (var response in responses)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri}");
        }

        (await TestData.CountRowsAsync(Factory.ConnectionString, "ticket_types")).ShouldBe(1);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, ticketTypeA))!.Value.ShouldBe((100, "25.00", 1L));
    }

    [Fact]
    public async Task Another_organizers_venue_cannot_be_attached_and_gets_the_same_error_as_an_unknown_one()
    {
        var venueA = await TestData.InsertVenueAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA);
        var eventB = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, title: "B's event");
        var start = DateTimeOffset.UtcNow.AddDays(10);

        var create = await AdminB.PostAsJsonAsync("/api/v1/events", new { title = "New", startsAt = start, endsAt = start.AddHours(1), venueId = venueA });
        var update = await AdminB.PutAsJsonAsync($"/api/v1/events/{eventB}", new { title = "B's event", startsAt = start, endsAt = start.AddHours(1), venueId = venueA, version = 1 });
        var unknown = await AdminB.PutAsJsonAsync($"/api/v1/events/{eventB}", new { title = "B's event", startsAt = start, endsAt = start.AddHours(1), venueId = Guid.CreateVersion7(), version = 1 });

        foreach (var response in new[] { create, update, unknown })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await ReadJsonAsync(response))["errors"]!["venueId"]![0]!.GetValue<string>().ShouldBe("Venue not found.");
        }

        (await TestData.ReadEventVenueIdAsync(Factory.ConnectionString, eventB)).ShouldBeNull();
        (await TestData.ReadEventAsync(Factory.ConnectionString, eventB))!.Version.ShouldBe(1);
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(1);
    }

    [Fact]
    public async Task Filtering_events_by_another_organizers_venue_returns_nothing()
    {
        var venueA = await TestData.InsertVenueAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA);
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, venueId: venueA);
        await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB);

        var list = await ReadJsonAsync(await AdminB.GetAsync($"/api/v1/events?venueId={venueA}"));

        list["data"]!.AsArray().ShouldBeEmpty();
        list["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task Row_locks_find_no_foreign_or_deleted_row_and_take_no_lock_on_it()
    {
        var venueA = await TestData.InsertVenueAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA);
        var eventA = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerA, venueId: venueA);
        var deletedB = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OrganizerB, isDeleted: true);

        await using var scopeB = Factory.Services.CreateAsyncScope();
        scopeB.ServiceProvider.GetRequiredService<TenantContext>().Use(TestData.OrganizerB);
        var eventsB = scopeB.ServiceProvider.GetRequiredService<IEventRepository>();
        var venuesB = scopeB.ServiceProvider.GetRequiredService<IVenueRepository>();

        await scopeB.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteInTransactionAsync(
            async ct =>
            {
                (await eventsB.LockAsync(eventA, forShare: false, ct)).ShouldBeNull();
                (await eventsB.LockAsync(deletedB, forShare: false, ct)).ShouldBeNull();
                (await venuesB.LockAsync(venueA, exclusive: false, ct)).ShouldBeFalse();
                (await venuesB.LockAsync(venueA, exclusive: true, ct)).ShouldBeFalse();

                // B's transaction is still open: if it had locked A's rows, A's own exclusive locks would wait for it.
                await using var scopeA = Factory.Services.CreateAsyncScope();
                scopeA.ServiceProvider.GetRequiredService<TenantContext>().Use(TestData.OrganizerA);
                var eventsA = scopeA.ServiceProvider.GetRequiredService<IEventRepository>();
                var venuesA = scopeA.ServiceProvider.GetRequiredService<IVenueRepository>();
                var lockedByA = scopeA.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteInTransactionAsync(
                    async innerCt =>
                    {
                        (await eventsA.LockAsync(eventA, forShare: false, innerCt)).ShouldBe(new EventLock(venueA));
                        (await venuesA.LockAsync(venueA, exclusive: true, innerCt)).ShouldBeTrue();
                    },
                    ct);

                await lockedByA.WaitAsync(TimeSpan.FromSeconds(2), ct);
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>T100, SC-305, plan Complexity Tracking: the raw order and ticket type row locks name the organizer themselves.</summary>
    [Fact]
    public async Task Order_and_ticket_type_row_locks_find_no_foreign_row_and_take_no_lock_on_it()
    {
        var (_, typeA, orderA) = await ArrangeOrganizerAOrdersAsync();

        await using var scopeB = ScopeOf(TestData.OrganizerB);
        var ordersB = scopeB.ServiceProvider.GetRequiredService<IOrderRepository>();
        var typesB = scopeB.ServiceProvider.GetRequiredService<ITicketTypeRepository>();

        await scopeB.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteInTransactionAsync(
            async ct =>
            {
                (await ordersB.LockAsync(orderA, null, ct)).ShouldBeFalse();
                (await ordersB.LockAsync(orderA, "attendee-1", ct)).ShouldBeFalse();
                (await typesB.LockAsync([typeA], ct)).ShouldBeEmpty();

                // B's transaction is still open: if it had locked A's rows, A's own locks would wait for it.
                await using var scopeA = ScopeOf(TestData.OrganizerA);
                var ordersA = scopeA.ServiceProvider.GetRequiredService<IOrderRepository>();
                var typesA = scopeA.ServiceProvider.GetRequiredService<ITicketTypeRepository>();
                var lockedByA = scopeA.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteInTransactionAsync(
                    async innerCt =>
                    {
                        (await typesA.LockAsync([typeA], innerCt)).ShouldBe([typeA]);
                        (await ordersA.LockAsync(orderA, "attendee-1", innerCt)).ShouldBeTrue();
                        (await ordersA.LockAsync(orderA, "someone-else", innerCt)).ShouldBeFalse();
                    },
                    ct);

                await lockedByA.WaitAsync(TimeSpan.FromSeconds(2), ct);
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>T100, SC-305: counts, searches and the event delete check under organizer B never see organizer A's orders, even for A's own ticket type and event IDs.</summary>
    [Fact]
    public async Task Counts_searches_and_delete_checks_ignore_another_organizers_orders_for_the_same_ids()
    {
        var (eventA, typeA, _) = await ArrangeOrganizerAOrdersAsync();
        var now = DateTimeOffset.UtcNow;

        await using (var scopeA = ScopeOf(TestData.OrganizerA))
        {
            var ordersA = scopeA.ServiceProvider.GetRequiredService<IOrderRepository>();
            var countsA = await ordersA.GetTicketCountsAsync([typeA], now, TestContext.Current.CancellationToken);
            countsA.SoldOf(typeA).ShouldBe(2);
            countsA.HeldOf(typeA).ShouldBe(1);
            (await ordersA.SearchAsync(new ListOrdersQuery(1, 50, EventId: eventA), now, TestContext.Current.CancellationToken)).TotalCount.ShouldBe(3);
            (await ordersA.CountBlockingEventDeleteAsync(eventA, TestContext.Current.CancellationToken)).ShouldBe(1);
        }

        await using var scopeB = ScopeOf(TestData.OrganizerB);
        var ordersB = scopeB.ServiceProvider.GetRequiredService<IOrderRepository>();
        var countsB = await ordersB.GetTicketCountsAsync([typeA], now, TestContext.Current.CancellationToken);

        countsB.SoldOf(typeA).ShouldBe(0);
        countsB.HeldOf(typeA).ShouldBe(0);
        countsB.AvailableOf(typeA, 100).ShouldBe(100);
        var byEvent = await ordersB.SearchAsync(new ListOrdersQuery(1, 50, EventId: eventA), now, TestContext.Current.CancellationToken);
        byEvent.TotalCount.ShouldBe(0);
        byEvent.Items.ShouldBeEmpty();
        var byType = await ordersB.SearchAsync(new ListOrdersQuery(1, 50, TicketTypeId: typeA), now, TestContext.Current.CancellationToken);
        byType.TotalCount.ShouldBe(0);
        (await ordersB.SearchAsync(new ListOrdersQuery(1, 50), now, TestContext.Current.CancellationToken)).TotalCount.ShouldBe(0);
        (await ordersB.SearchMineAsync(new ListMyOrdersQuery("attendee-1", 1, 50), TestContext.Current.CancellationToken)).TotalCount.ShouldBe(0);
        (await ordersB.CountBlockingEventDeleteAsync(eventA, TestContext.Current.CancellationToken)).ShouldBe(0);
        (await ordersB.GetDetailAsync(Guid.Empty, null, TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    /// <summary>T100, SC-305, API-10: the same key and caller in two organizers are two records, and one organizer never sees the other's stored response.</summary>
    [Fact]
    public async Task The_same_idempotency_key_in_two_organizers_gives_two_records_and_no_shared_replay()
    {
        var fingerprint = new byte[32];
        var stored = new StoredResponse(201, "{\"data\":\"organizer A only\"}", "/api/v1/me/orders/1");

        await using (var scopeA = ScopeOf(TestData.OrganizerA))
        {
            var storeA = scopeA.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            (await storeA.TryClaimAsync("attendee-1", "shared-key", fingerprint, TestContext.Current.CancellationToken)).ShouldBeOfType<IdempotencyClaim.Claimed>();
            await storeA.CompleteAsync("attendee-1", "shared-key", stored, TestContext.Current.CancellationToken);
        }

        await using (var scopeB = ScopeOf(TestData.OrganizerB))
        {
            var storeB = scopeB.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            (await storeB.TryClaimAsync("attendee-1", "shared-key", fingerprint, TestContext.Current.CancellationToken)).ShouldBeOfType<IdempotencyClaim.Claimed>();
            await storeB.ReleaseAsync("attendee-1", "shared-key", TestContext.Current.CancellationToken);
        }

        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM idempotency_records WHERE key = 'shared-key' AND state = 'completed'")).ShouldBe(1);
        await using var again = ScopeOf(TestData.OrganizerA);
        var replay = await again.ServiceProvider.GetRequiredService<IIdempotencyStore>()
            .TryClaimAsync("attendee-1", "shared-key", fingerprint, TestContext.Current.CancellationToken);
        replay.ShouldBeOfType<IdempotencyClaim.Completed>().Response.ShouldBe(stored);
    }

    private AsyncServiceScope ScopeOf(Guid tenantId)
    {
        var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(tenantId);
        return scope;
    }

    /// <summary>Organizer A: one event and ticket type with a paid order of 2, an awaiting order of 1 and a cancelled order of 4; returns the IDs and the awaiting order.</summary>
    private async Task<(Guid EventId, Guid TypeId, Guid AwaitingOrderId)> ArrangeOrganizerAOrdersAsync()
    {
        var cs = Factory.ConnectionString;
        var eventA = await TestData.InsertEventAsync(cs, tenantId: TestData.OrganizerA);
        var typeA = await TestData.InsertTicketTypeAsync(cs, eventA, tenantId: TestData.OrganizerA, quantity: 100);
        await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventA, "attendee-1", "paid", [new(typeA, 2)], tickets: true);
        var awaiting = await OrderTestHelpers.InsertOrderAsync(
            cs, TestData.OrganizerA, eventA, "attendee-1", "awaiting_payment", [new(typeA, 1)], holdExpiresAt: DateTimeOffset.UtcNow.AddMinutes(10));
        await OrderTestHelpers.InsertOrderAsync(cs, TestData.OrganizerA, eventA, "attendee-2", "cancelled", [new(typeA, 4)]);
        return (eventA, typeA, awaiting);
    }

    private static Guid TenantFor(string kind) => kind == "suspended" ? TestData.OrganizerC : TestData.OrganizerA;

    private static string TokenFor(string kind) => kind switch
    {
        "none" => TestTokens.WithoutTenant(),
        "repeated" => TestTokens.WithTenants(TestData.OrganizerA.ToString(), TestData.OrganizerB.ToString()),
        "empty" => TestTokens.WithTenants(string.Empty),
        "not-a-guid" => TestTokens.WithTenants("organizer-a"),
        "empty-guid" => TestTokens.WithTenants(Guid.Empty.ToString()),
        "unknown" => TestTokens.WithTenants(Guid.CreateVersion7().ToString()),
        "suspended" => TestTokens.WithTenants(TestData.OrganizerC.ToString()),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static async Task ShouldBeForbiddenAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri}");
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var problem = await ReadJsonAsync(response);
        problem["status"]!.GetValue<int>().ShouldBe(403);
        problem["traceId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        problem["correlationId"]!.GetValue<string>().ShouldBe(CorrelationIdOf(response));
    }
}
