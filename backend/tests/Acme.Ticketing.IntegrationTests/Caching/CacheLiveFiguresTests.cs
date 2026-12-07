using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>SC-1107, FR-1107, research R102: sold, held and available are right on every read, however the order changes, while the fields stay cached.</summary>
public sealed class CacheLiveFiguresTests : CacheTestBase
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    protected override Action<IServiceCollection>? ConfigureServices => services => services.AddSingleton<TimeProvider>(_clock);

    [Fact]
    public async Task Figures_follow_place_pay_cancel_refund_and_expiry_while_every_read_is_a_hit()
    {
        using var attendee = Factory.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        var eventId = (await CreateEventAsync(Admin))["id"]!.GetValue<Guid>();
        var typeId = (await CreateTicketTypeAsync(Admin, eventId, quantity: 10))["id"]!.GetValue<Guid>();
        await ExpectAsync(eventId, typeId, 0, 0, 10);
        Meters.Clear();

        var a = await PlaceAsync(attendee, eventId, typeId, 2);
        await ExpectAsync(eventId, typeId, 0, 2, 8);

        await PostAsync(attendee, $"/api/v1/me/orders/{a}/pay", new { paymentToken = "tok_sandbox_success" });
        await ExpectAsync(eventId, typeId, 2, 0, 8);

        var b = await PlaceAsync(attendee, eventId, typeId, 3);
        await ExpectAsync(eventId, typeId, 2, 3, 5);
        await PostAsync(attendee, $"/api/v1/me/orders/{b}/cancel", null);
        await ExpectAsync(eventId, typeId, 2, 0, 8);

        (await PostAsync(Admin, $"/api/v1/orders/{a}/refund", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ExpectAsync(eventId, typeId, 0, 0, 10);

        await PlaceAsync(attendee, eventId, typeId, 1);
        await ExpectAsync(eventId, typeId, 0, 1, 9);
        _clock.Advance(TimeSpan.FromMinutes(16));
        await ExpectAsync(eventId, typeId, 0, 0, 10);

        Meters.Count("cache.hits", "kind=ticket-type").ShouldBeGreaterThanOrEqualTo(12);
        Meters.Count("cache.misses", "kind=ticket-type").ShouldBe(0);
    }

    private async Task ExpectAsync(Guid eventId, Guid typeId, int sold, int held, int available)
    {
        var item = await DataAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}/ticket-types/{typeId}"));
        var listed = (await DataAsync(await GetAsync(Admin, $"/api/v1/events/{eventId}/ticket-types?pageSize=50"))).AsArray().Single()!;

        foreach (var node in new[] { item, listed })
        {
            node["ticketsSold"]!.GetValue<int>().ShouldBe(sold);
            node["ticketsHeld"]!.GetValue<int>().ShouldBe(held);
            node["ticketsAvailable"]!.GetValue<int>().ShouldBe(available);
        }
    }

    private async Task<Guid> PlaceAsync(HttpClient client, Guid eventId, Guid typeId, int quantity)
    {
        var response = await PostAsync(client, "/api/v1/me/orders", new
        {
            eventId,
            buyerName = "Ada Attendee",
            buyerEmail = "ada@example.com",
            lines = new[] { new { ticketTypeId = typeId, quantity } },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await DataAsync2(response))["id"]!.GetValue<Guid>();
    }

    private static async Task<JsonNode> DataAsync2(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!;

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }
}
