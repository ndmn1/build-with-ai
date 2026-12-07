using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>Feature 012 US4 scenarios 1 and 2 (T093): alert preferences through the API.</summary>
public sealed class AlertPreferencesApiTests(NotificationsFactory factory) : IntegrationTestBase(factory), IClassFixture<NotificationsFactory>
{
    private const string Url = "/api/v1/alert-preferences";

    private static object Body(string? email = "jo@organizer.example", string? phone = "+84901234567", long? version = 0, params string[] kinds) => new
    {
        email,
        phone,
        version,
        subscriptions = (kinds.Length == 0 ? ["order-paid"] : kinds).Select(k => new { kind = k, channel = "email" }).ToArray(),
    };

    private async Task<long> PutAsync(string userId, object body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var response = await Client.PutAsJsonAsync($"{Url}/{userId}", body);
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
        return (await ReadJsonAsync(response))["data"]!["version"]!.GetValue<long>();
    }

    private async Task<JsonArray> AuditAsync(string action) =>
        (await ReadJsonAsync(await Client.GetAsync($"/api/v1/audit-records?action={action}&pageSize=100")))["data"]!.AsArray();

    [Fact]
    public async Task Put_creates_with_201_and_a_location_and_masks_the_addresses()
    {
        var response = await Client.PutAsJsonAsync($"{Url}/jo", Body(kinds: ["order-paid", "sold-out"]));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location!.AbsolutePath.ShouldBe("/api/v1/alert-preferences/jo");
        var data = (await ReadJsonAsync(response))["data"]!;
        data["userId"]!.GetValue<string>().ShouldBe("jo");
        data["email"]!.GetValue<string>().ShouldBe("j***@o***.example");
        data["phone"]!.GetValue<string>().ShouldBe("+84 *** ** 67");
        data["subscriptions"]!.AsArray().Select(s => s!["kind"]!.GetValue<string>()).ShouldBe(["order-paid", "sold-out"], ignoreOrder: true);
        data["version"]!.GetValue<long>().ShouldBeGreaterThan(0);
        (await Client.GetAsync(response.Headers.Location)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Get_returns_masked_addresses_and_never_the_stored_value()
    {
        await PutAsync("jo", Body());

        var response = await Client.GetAsync($"{Url}/jo");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync();
        text.ShouldNotContain("jo@organizer.example");
        text.ShouldNotContain("84901234567");
        text.ShouldContain("j***@o***.example");
    }

    [Fact]
    public async Task Put_replaces_with_200_and_an_omitted_address_is_cleared()
    {
        var version = await PutAsync("jo", Body());

        var replaced = await Client.PutAsJsonAsync($"{Url}/jo", new { email = "jo@organizer.example", version, subscriptions = new[] { new { kind = "order-refunded", channel = "email" } } });

        replaced.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = (await ReadJsonAsync(replaced))["data"]!;
        data["phone"].ShouldBeNull();
        data["version"]!.GetValue<long>().ShouldBe(version + 1);
        data["subscriptions"]!.AsArray().Select(s => s!["kind"]!.GetValue<string>()).ShouldBe(["order-refunded"]);
        var read = (await ReadJsonAsync(await Client.GetAsync($"{Url}/jo")))["data"]!;
        read["phone"].ShouldBeNull();
        read["subscriptions"]!.AsArray().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Replacing_only_the_subscriptions_still_bumps_the_version()
    {
        var version = await PutAsync("jo", Body());

        var next = await PutAsync("jo", Body(version: version, kinds: ["order-paid", "event-changed"]), HttpStatusCode.OK);

        next.ShouldBe(version + 1);
    }

    [Fact]
    public async Task A_stale_version_is_409_and_creating_with_a_version_is_409()
    {
        var version = await PutAsync("jo", Body());
        await PutAsync("jo", Body(version: version, kinds: ["sold-out"]), HttpStatusCode.OK);

        (await Client.PutAsJsonAsync($"{Url}/jo", Body(version: version))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Client.PutAsJsonAsync($"{Url}/amy", Body(version: 3))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadJsonAsync(await Client.GetAsync($"{Url}/jo")))["data"]!["subscriptions"]!.AsArray().Single()!["kind"]!.GetValue<string>().ShouldBe("sold-out");
    }

    [Fact]
    public async Task An_invalid_body_is_400_with_field_errors()
    {
        var response = await Client.PutAsJsonAsync($"{Url}/jo", new
        {
            email = "jo@",
            phone = "0901",
            version = 0,
            subscriptions = new object[] { new { kind = "weather", channel = "email" }, new { kind = "order-paid", channel = "sms", changeKinds = new[] { "price" } } },
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await ReadJsonAsync(response))["errors"]!.AsObject().Select(e => e.Key).ToList();
        errors.ShouldContain("email");
        errors.ShouldContain("phone");
        errors.ShouldContain("subscriptions[0].kind");
        errors.ShouldContain("subscriptions[1].changeKinds");
    }

    [Fact]
    public async Task A_user_id_over_100_characters_is_400_naming_user_id()
    {
        var response = await Client.PutAsJsonAsync($"{Url}/{new string('u', 101)}", Body());

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadJsonAsync(response))["errors"]!.AsObject().Select(e => e.Key).ShouldContain("userId");
    }

    [Fact]
    public async Task List_is_an_offset_page_sorted_by_user_id_with_masked_addresses()
    {
        foreach (var user in new[] { "charlie", "alice", "bob" })
        {
            await PutAsync(user, Body());
        }

        var all = await ReadJsonAsync(await Client.GetAsync(Url));
        all["data"]!.AsArray().Select(i => i!["userId"]!.GetValue<string>()).ShouldBe(["alice", "bob", "charlie"]);
        all["meta"]!["page"]!.GetValue<int>().ShouldBe(1);
        all["meta"]!["pageSize"]!.GetValue<int>().ShouldBe(20);
        all["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(3);

        var second = await ReadJsonAsync(await Client.GetAsync($"{Url}?page=2&pageSize=2"));
        second["data"]!.AsArray().Select(i => i!["userId"]!.GetValue<string>()).ShouldBe(["charlie"]);
        second["meta"]!["totalPages"]!.GetValue<int>().ShouldBe(2);
        (await Client.GetAsync($"{Url}?pageSize=101")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Client.GetAsync($"{Url}?sort=userId")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        all.ToJsonString().ShouldNotContain("jo@organizer.example");
    }

    [Fact]
    public async Task Delete_is_204_then_404_and_a_get_of_a_missing_user_is_404()
    {
        await PutAsync("jo", Body());

        (await Client.DeleteAsync($"{Url}/jo")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Client.DeleteAsync($"{Url}/jo")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.GetAsync($"{Url}/jo")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Updates_and_deletes_are_audited_with_the_addresses_masked()
    {
        var version = await PutAsync("jo", Body());
        await PutAsync("jo", Body(email: "jo@organizer.example", phone: null, version: version, kinds: ["order-paid", "sold-out"]), HttpStatusCode.OK);
        await Client.DeleteAsync($"{Url}/jo");

        var updated = await AuditAsync("alert-preference.updated");
        var deleted = await AuditAsync("alert-preference.deleted");

        updated.Count.ShouldBe(2);
        deleted.Count.ShouldBe(1);
        var text = updated.ToJsonString() + deleted.ToJsonString();
        text.ShouldNotContain("jo@organizer.example");
        text.ShouldNotContain("+84901234567");
        text.ShouldContain("j***@o***.example");
        text.ShouldContain("84 *** ** 67");
        updated.ShouldAllBe(r => r!["actor"]!["id"]!.GetValue<string>() == DefaultUserId);
    }

    [Fact]
    public async Task Another_organizers_user_is_404_and_the_same_user_id_is_a_separate_preference()
    {
        await PutAsync("jo", Body());
        using var otherAdmin = ClientWithToken(TestTokens.AdminOf(TestData.OrganizerB));

        (await otherAdmin.GetAsync($"{Url}/jo")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await otherAdmin.DeleteAsync($"{Url}/jo")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ReadJsonAsync(await otherAdmin.GetAsync(Url)))["data"]!.AsArray().ShouldBeEmpty();
        (await otherAdmin.PutAsJsonAsync($"{Url}/jo", Body(email: "b-jo@organizer.example"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Client.GetAsync($"{Url}/jo")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_same_event_triggers_different_messages_for_two_organizers_preferences()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerB);
        using var adminB = ClientWithToken(TestTokens.AdminOf(TestData.OrganizerB));
        (await Client.PutAsJsonAsync($"{Url}/a-admin", Body(email: "a-admin@example.test", kinds: ["order-paid"]))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Client.PutAsJsonAsync($"{Url}/a-quiet", Body(email: "a-quiet@example.test", kinds: ["event-changed"]))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await adminB.PutAsJsonAsync($"{Url}/b-admin", Body(email: "b-admin@example.test", kinds: ["order-paid", "sold-out"]))).StatusCode.ShouldBe(HttpStatusCode.Created);
        using var scenario = new NotificationScenario(Factory);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId);

        await scenario.PayAsync(attendee, orderId);

        await MessagingTestHelpers.WaitUntilAsync(
            async () =>
            {
                var rows = await NotificationTestSupport.RowsAsync(Factory);
                return rows.Count >= 3 && rows.All(r => r.Status is "sent" or "skipped" or "failed");
            },
            "organizer A's confirmation, skipped sms and alert to settle");
        var rows = await NotificationTestSupport.RowsAsync(Factory);
        rows.Where(r => r.Kind.StartsWith("alert-", StringComparison.Ordinal)).Select(r => (r.Kind, r.RecipientRef)).ShouldBe([("alert-order-paid", "a-admin")]);
        rows.ShouldAllBe(r => r.TenantId == TestData.OrganizerA);
    }
}
