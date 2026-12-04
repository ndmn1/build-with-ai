using System.Diagnostics;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-308: with 10 000 orders stored for one organizer, p95 of placing an order (the provider isn't involved), the attendee's
/// order list, the organizer's order list with and without filters and one order's get stays under 1 s on a developer machine.
/// Excluded from CI (shared runners vary); run with <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class OrdersPerformanceTests(ApiFactory factory) : OrderTestBase(factory)
{
    private const int OrderCount = 10_000;
    private const int Requests = 200;
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task Place_attendee_list_organizer_list_and_get_p95_stay_under_one_second()
    {
        var (eventId, ticketTypeId) = await ArrangeOnSaleAsync(quantity: 1_000_000);
        await BulkInsertAsync(eventId, ticketTypeId);
        var orderIds = await SampleOrderIdsAsync();
        var attendee = Attendee(7);
        var admin = Client;

        // Warm up connections, JIT and query plans.
        await attendee.GetAsync(MyOrders);
        await admin.GetAsync(AdminOrders);
        await attendee.GetAsync(MyOrder(orderIds[0].Id));

        var place = await TimeAsync(async i =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, MyOrders) { Content = JsonContent.Create(PlaceBody(eventId, (ticketTypeId, 1))) };
            request.Headers.Add("Idempotency-Key", $"perf-{i}-{Guid.NewGuid():N}");
            return await Attendee(1000 + i).SendAsync(request);
        });
        var mine = await TimeAsync(i => attendee.GetAsync($"{MyOrders}?page={1 + (i % 20)}"));
        var adminList = await TimeAsync(i => admin.GetAsync($"{AdminOrders}?page={1 + (i % 20)}"));
        var filtered = await TimeAsync(i => admin.GetAsync($"{AdminOrders}?eventId={eventId}&status=paid&sortBy=total&sortDirection=desc&page={1 + (i % 10)}"));
        var byEmail = await TimeAsync(i => admin.GetAsync($"{AdminOrders}?buyerEmail=buyer{i % 500}@example.com"));
        var get = await TimeAsync(i => attendee.GetAsync(MyOrder(orderIds[i % orderIds.Count].Id)));

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"SC-308 with {OrderCount} orders: place p95 = {place.TotalMilliseconds:F1} ms, my list p95 = {mine.TotalMilliseconds:F1} ms, " +
            $"organizer list p95 = {adminList.TotalMilliseconds:F1} ms, filtered list p95 = {filtered.TotalMilliseconds:F1} ms, " +
            $"email filter p95 = {byEmail.TotalMilliseconds:F1} ms, get p95 = {get.TotalMilliseconds:F1} ms");

        foreach (var time in new[] { place, mine, adminList, filtered, byEmail, get })
        {
            time.ShouldBeLessThan(Target);
        }
    }

    private static async Task<TimeSpan> TimeAsync(Func<int, Task<HttpResponseMessage>> send)
    {
        var times = new List<TimeSpan>(Requests);
        for (var i = 0; i < Requests; i++)
        {
            var stopwatch = Stopwatch.StartNew();
            using var response = await send(i);
            await response.Content.ReadAsByteArrayAsync();
            stopwatch.Stop();
            response.EnsureSuccessStatusCode();
            times.Add(stopwatch.Elapsed);
        }

        var ordered = times.Order().ToList();
        return ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1];
    }

    /// <summary>10 000 orders of one ticket type in one statement: mostly paid, some awaiting, cancelled or expired.</summary>
    private async Task BulkInsertAsync(Guid eventId, Guid ticketTypeId)
    {
        await OrderTestHelpers.ExecuteAsync(
            Factory.ConnectionString,
            $"""
            INSERT INTO orders (id, tenant_id, event_id, attendee_id, buyer_name, buyer_email, buyer_email_normalized, status, currency, total,
                                ticket_count, hold_expires_at, declined_payment_count, request_key, placed_at, is_deleted,
                                version, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), '{TestData.OrganizerA}', '{eventId}', 'attendee-' || (n % 50), 'Buyer ' || n,
                   'buyer' || (n % 500) || '@example.com', 'buyer' || (n % 500) || '@example.com',
                   (ARRAY['paid', 'paid', 'paid', 'cancelled', 'expired'])[1 + n % 5], 'EUR', 25.00, 1,
                   now() - interval '1 day' + (n || ' seconds')::interval, 0, 'bulk-' || n,
                   now() - (n || ' seconds')::interval, false, 1, now(), 'seed', now(), 'seed'
            FROM generate_series(1, {OrderCount}) AS n;
            """);
        await OrderTestHelpers.ExecuteAsync(
            Factory.ConnectionString,
            $"""
            INSERT INTO order_lines (id, tenant_id, order_id, ticket_type_id, ticket_type_name, unit_price, quantity, line_total,
                                     version, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), tenant_id, id, '{ticketTypeId}', 'General admission', 25.00, 1, 25.00, 1, now(), 'seed', now(), 'seed'
            FROM orders WHERE request_key LIKE 'bulk-%';
            """);
        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "ANALYZE orders; ANALYZE order_lines;");
    }

    private async Task<List<(Guid Id, string Attendee)>> SampleOrderIdsAsync()
    {
        var ids = new List<(Guid, string)>();
        await using var connection = new Npgsql.NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("SELECT id, attendee_id FROM orders WHERE attendee_id = 'attendee-7' LIMIT 200", connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add((reader.GetGuid(0), reader.GetString(1)));
        }

        return ids;
    }
}
