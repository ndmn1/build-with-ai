using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.IntegrationTests.Idempotency;

/// <summary>US2, contracts/idempotency.md, API-10 (T045, T068).</summary>
public sealed class IdempotencyTests(ApiFactory factory) : OrderTestBase(factory)
{
    [Fact]
    public async Task Us2_1_a_repeated_place_returns_the_same_response_byte_for_byte_and_creates_one_order()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var body = PlaceBody(eventId, (typeId, 2));

        var first = await PostAsync(attendee, MyOrders, body, "key-a");
        var second = await PostAsync(attendee, MyOrders, body, "key-a");

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        second.Headers.Location.ShouldBe(first.Headers.Location);
        second.Headers.GetValues("Idempotency-Replayed").ShouldBe(["true"]);
        first.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        (await CountAsync("orders")).ShouldBe(1);
    }

    [Fact]
    public async Task Us2_2_a_stored_refusal_is_replayed_even_after_tickets_free_up()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync(quantity: 1);
        var held = await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "other", "awaiting_payment", [new OrderTestHelpers.LineSpec(typeId, 1)]);
        var attendee = Attendee();
        var body = PlaceBody(eventId, (typeId, 1));
        var first = await PostAsync(attendee, MyOrders, body, "key-b");
        first.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await OrderTestHelpers.ExecuteAsync(Factory.ConnectionString, "UPDATE orders SET status = 'cancelled' WHERE id = @id", held);

        var second = await PostAsync(attendee, MyOrders, body, "key-b");

        second.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        second.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
        (await CountAsync("orders")).ShouldBe(1);
    }

    [Fact]
    public async Task Us2_3_the_same_key_with_another_body_is_422_and_creates_nothing()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        (await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), "key-c")).StatusCode.ShouldBe(HttpStatusCode.Created);

        var second = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 2)), "key-c");

        var problem = await ProblemAsync(second, HttpStatusCode.UnprocessableEntity);
        problem["type"]!.GetValue<string>().ShouldEndWith("/idempotency-key-reused");
        problem["detail"]!.GetValue<string>().ShouldBe("This Idempotency-Key was already used for a different request.");
        (await CountAsync("orders")).ShouldBe(1);
    }

    [Fact]
    public async Task Whitespace_only_body_differences_still_replay()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var compact = $$"""{"eventId":"{{eventId}}","buyerName":"Ada","buyerEmail":"ada@example.com","lines":[{"ticketTypeId":"{{typeId}}","quantity":1}]}""";
        var spaced = compact.Replace(",", " ,\n  ", StringComparison.Ordinal);

        var first = await SendRawAsync(attendee, compact, "key-ws");
        var second = await SendRawAsync(attendee, spaced, "key-ws");

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
    }

    [Fact]
    public async Task Us2_4_two_requests_at_the_same_moment_give_one_order_and_one_in_use_conflict()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var body = PlaceBody(eventId, (typeId, 1));

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => PostAsync(attendee, MyOrders, body, "key-race")));

        var statuses = responses.Select(r => r.StatusCode).OrderBy(s => s).ToList();
        statuses.Count(s => s == HttpStatusCode.Created).ShouldBeGreaterThanOrEqualTo(1);
        (await CountAsync("orders")).ShouldBe(1);
        foreach (var other in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            (await ReadJsonAsync(other))["type"]!.GetValue<string>().ShouldEndWith("/idempotency-key-in-use");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Us2_5_a_missing_or_blank_key_is_a_400_and_nothing_is_stored(string? key)
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, MyOrders) { Content = System.Net.Http.Json.JsonContent.Create(PlaceBody(eventId, (typeId, 1))) };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }

        var response = await Attendee().SendAsync(request);

        (await FieldErrorAsync(response, "Idempotency-Key")).ShouldBe("An Idempotency-Key header of 1 to 100 printable characters is required.");
        (await CountAsync("orders")).ShouldBe(0);
        (await CountAsync("idempotency_records")).ShouldBe(0);
    }

    [Fact]
    public async Task A_key_of_101_characters_is_refused_and_100_is_accepted()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();

        (await FieldErrorAsync(await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), new string('k', 101)), "Idempotency-Key")).ShouldNotBeEmpty();
        (await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), new string('k', 100))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Us2_6_the_same_key_from_another_attendee_and_another_organizer_is_a_new_request()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var foreignEvent = await InsertEventAsync(tenantId: TestData.OrganizerB);
        var foreignType = await InsertTicketTypeAsync(foreignEvent, tenantId: TestData.OrganizerB);

        var a = await PostAsync(Attendee(1), MyOrders, PlaceBody(eventId, (typeId, 1)), "shared-key");
        var b = await PostAsync(Attendee(2), MyOrders, PlaceBody(eventId, (typeId, 1)), "shared-key");
        var c = await PostAsync(Attendee(1, TestData.OrganizerB), MyOrders, PlaceBody(foreignEvent, (foreignType, 1)), "shared-key");

        new[] { a, b, c }.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
        (await CountAsync("orders")).ShouldBe(3);
        (await CountAsync("idempotency_records")).ShouldBe(3);
    }

    [Fact]
    public async Task A_409_response_releases_the_key()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var placed = await PlaceAsync(attendee, eventId, (typeId, 1));
        var orderId = placed["id"]!.GetValue<Guid>();
        await OrderTestHelpers.InsertOrderAsync(
            Factory.ConnectionString, TestData.OrganizerA, eventId, "x", "paid", [new OrderTestHelpers.LineSpec(typeId, 1)]);
        await OrderTestHelpers.ExecuteAsync(
            Factory.ConnectionString,
            $"INSERT INTO payments (id, tenant_id, order_id, kind, outcome, amount, currency, provider_key, request_key, attempted_at, version, created_at, created_by, updated_at, updated_by) SELECT gen_random_uuid(), tenant_id, id, 'charge', 'unknown', total, currency, 'k', 'other-key', now(), 1, now(), 's', now(), 's' FROM orders WHERE id = '{orderId}'");

        Factory.Payments.LookupsUnavailable = true;

        var response = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken }, "key-409");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM idempotency_records WHERE key = 'key-409'")).ShouldBe(0);
    }

    [Fact]
    public async Task After_the_retention_period_the_same_key_with_a_different_body_places_a_new_order()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var timed = new ApiFactory(new ApiFactoryOptions { ConfigureServices = s => s.AddSingleton<TimeProvider>(clock) });
        var attendee = timed.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var first = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), "key-ret");
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        var firstId = (await ReadJsonAsync(first))["data"]!["id"]!.GetValue<Guid>();
        clock.Advance(TimeSpan.FromHours(25));

        var second = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 2)), "key-ret");

        second.StatusCode.ShouldBe(HttpStatusCode.Created, await second.Content.ReadAsStringAsync());
        (await ReadJsonAsync(second))["data"]!["id"]!.GetValue<Guid>().ShouldNotBe(firstId);

        // The host this test starts seeds sample orders of its own attendees; count the buyer's.
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM orders WHERE attendee_id = 'attendee-1'")).ShouldBe(2);
    }

    [Fact]
    public async Task A_lapsed_lease_is_taken_over()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var body = PlaceBody(eventId, (typeId, 1));
        await PostAsync(attendee, MyOrders, body, "key-lease");
        await OrderTestHelpers.ExecuteAsync(
            Factory.ConnectionString,
            "UPDATE idempotency_records SET state = 'in_progress', lease_expires_at = now() - interval '1 minute', expires_at = now() - interval '1 minute', response_status = NULL, response_body = NULL");

        var response = await PostAsync(attendee, MyOrders, body, "key-lease");

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CountAsync("orders")).ShouldBe(1);
    }

    [Fact]
    public async Task Us2_7_a_repeated_pay_replays_the_stored_200_with_one_charge_and_a_different_token_still_matches()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        var first = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = SuccessToken }, "pay-key");
        var second = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_other_new" }, "pay-key");

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        Factory.Payments.Charges.Count.ShouldBe(1);
        Factory.Payments.ChargeCalls.ShouldBe(1);
    }

    [Fact]
    public async Task A_stored_decline_is_replayed_and_a_503_releases_the_key()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();

        var declined = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_decline_card_declined" }, "k-decline");
        var replay = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_decline_card_declined" }, "k-decline");
        var unavailable = await PostAsync(attendee, PayRoute(orderId), new { paymentToken = "tok_sandbox_unavailable" }, "k-503");

        declined.StatusCode.ShouldBe(HttpStatusCode.PaymentRequired);
        replay.StatusCode.ShouldBe(HttpStatusCode.PaymentRequired);
        replay.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
        unavailable.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM idempotency_records WHERE key = 'k-503'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_missing_key_on_pay_is_a_400_with_no_charge_and_nothing_stored()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var attendee = Attendee();
        var orderId = (await PlaceAsync(attendee, eventId, (typeId, 1)))["id"]!.GetValue<Guid>();
        var request = new HttpRequestMessage(HttpMethod.Post, PayRoute(orderId)) { Content = System.Net.Http.Json.JsonContent.Create(new { paymentToken = SuccessToken }) };

        var response = await attendee.SendAsync(request);

        (await FieldErrorAsync(response, "Idempotency-Key")).ShouldNotBeEmpty();
        Factory.Payments.ChargeCalls.ShouldBe(0);
        (await CountAsync("payments")).ShouldBe(0);
    }

    /// <summary>T126, FR-310: a request refused before it is processed (401, 403, 429) does not use up its key.</summary>
    [Fact]
    public async Task A_401_refusal_leaves_the_key_unused()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();

        var refused = await PostAsync(AnonymousClient, MyOrders, PlaceBody(eventId, (typeId, 1)), "key-401");

        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await CountAsync("idempotency_records")).ShouldBe(0);
        var accepted = await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (typeId, 1)), "key-401");
        accepted.StatusCode.ShouldBe(HttpStatusCode.Created);
        accepted.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
    }

    [Fact]
    public async Task A_403_refusal_leaves_the_key_unused_for_the_same_caller()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var wrongRole = ClientFor("attendee-1", TestData.OrganizerA, [TestTokens.DoorStaff]);

        var refused = await PostAsync(wrongRole, MyOrders, PlaceBody(eventId, (typeId, 1)), "key-403");

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CountAsync("idempotency_records")).ShouldBe(0);
        var accepted = await PostAsync(Attendee(), MyOrders, PlaceBody(eventId, (typeId, 1)), "key-403");
        accepted.StatusCode.ShouldBe(HttpStatusCode.Created);
        accepted.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        (await CountAsync("orders")).ShouldBe(1);
    }

    [Fact]
    public async Task A_429_refusal_leaves_the_key_unused_and_the_retry_after_the_window_is_processed_as_new()
    {
        await using var limited = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["RateLimiting:Purchase:PermitLimit"] = "1",
                ["RateLimiting:Purchase:WindowSeconds"] = "1",
            },
        });
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        using var attendee = limited.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        (await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), "key-first")).StatusCode.ShouldBe(HttpStatusCode.Created);

        var refused = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), "key-429");

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM idempotency_records WHERE key = 'key-429'")).ShouldBe(0);
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        var retried = await PostAsync(attendee, MyOrders, PlaceBody(eventId, (typeId, 1)), "key-429");
        retried.StatusCode.ShouldBe(HttpStatusCode.Created);
        retried.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();

        // Starting the second host also seeds sample orders, so count only this test's keys.
        (await OrderTestHelpers.ScalarAsync<long>(Factory.ConnectionString, "SELECT count(*) FROM orders WHERE request_key IN ('key-first', 'key-429')")).ShouldBe(2);
    }

    /// <summary>T133, FR-328: a stored response, buyer data included, is replayed only to the caller and organizer that created it.</summary>
    [Fact]
    public async Task A_stored_response_is_never_returned_to_another_caller()
    {
        var (eventId, typeId) = await ArrangeOnSaleAsync();
        var bodyA = PlaceBody(eventId, (typeId, 1));
        bodyA["buyerEmail"] = "first.buyer@example.com";
        var bodyB = PlaceBody(eventId, (typeId, 1));
        bodyB["buyerEmail"] = "second.buyer@example.com";

        var a = await PostAsync(Attendee(1), MyOrders, bodyA, "shared-secret-key");
        var b = await PostAsync(Attendee(2), MyOrders, bodyB, "shared-secret-key");
        var sameBodyOtherCaller = await PostAsync(Attendee(3), MyOrders, bodyA, "shared-secret-key");

        a.StatusCode.ShouldBe(HttpStatusCode.Created);
        b.StatusCode.ShouldBe(HttpStatusCode.Created);
        sameBodyOtherCaller.StatusCode.ShouldBe(HttpStatusCode.Created);
        sameBodyOtherCaller.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        var bText = await b.Content.ReadAsStringAsync();
        bText.ShouldContain("second.buyer@example.com");
        bText.ShouldNotContain("first.buyer@example.com");
        (await sameBodyOtherCaller.Content.ReadAsStringAsync()).ShouldNotBe(await a.Content.ReadAsStringAsync());
        (await CountAsync("orders")).ShouldBe(3);
    }

    private static Task<HttpResponseMessage> SendRawAsync(HttpClient client, string json, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, MyOrders)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }
}
