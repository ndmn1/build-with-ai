using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>Feature 012 US4 (T094): the message log, test messages and retries through the API, against a host with notifications on and Mailpit.</summary>
public sealed class NotificationMessagesApiTests(NotificationsFactory factory) : IntegrationTestBase(factory), IClassFixture<NotificationsFactory>
{
    private const string Url = "/api/v1/notification-messages";

    private static readonly DateTimeOffset Jan1 = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly MailpitClient _mailpit = new(PostgresFixture.Current.MailpitApiUrl);

    public override ValueTask DisposeAsync()
    {
        _mailpit.Dispose();
        return base.DisposeAsync();
    }

    private async Task<JsonNode> ListAsync(string query = "")
    {
        var response = await Client.GetAsync($"{Url}{query}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await ReadJsonAsync(response);
    }

    private static List<string> Ids(JsonNode list) => [.. list["data"]!.AsArray().Select(i => i!["id"]!.GetValue<string>())];

    [Fact]
    public async Task List_filters_by_status_channel_kind_and_creation_time_and_sorts_with_an_id_tie_break()
    {
        var oldSent = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerA, "sent", createdAt: Jan1);
        var failedSms = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerA, "failed", channel: "sms", createdAt: Jan1.AddDays(1), reason: "provider-rejected");
        var failedMail = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerA, "failed", kind: "alert-sold-out", createdAt: Jan1.AddDays(2));
        var sameTimeA = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerA, "skipped", createdAt: Jan1.AddDays(3));
        var sameTimeB = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerA, "skipped", createdAt: Jan1.AddDays(3));
        await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerB, "failed", createdAt: Jan1);

        Ids(await ListAsync()).Count.ShouldBe(5);
        Ids(await ListAsync("?status=failed")).ShouldBe([failedMail.ToString(), failedSms.ToString()]);
        Ids(await ListAsync("?channel=sms")).ShouldBe([failedSms.ToString()]);
        Ids(await ListAsync("?kind=alert-sold-out")).ShouldBe([failedMail.ToString()]);
        Ids(await ListAsync($"?createdFrom={Uri.EscapeDataString(Jan1.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))}&createdTo={Uri.EscapeDataString(Jan1.AddDays(3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))}&sort=createdAt"))
            .ShouldBe([failedSms.ToString(), failedMail.ToString()]);

        var ties = new[] { sameTimeA.ToString(), sameTimeB.ToString() }.Order().ToList();
        var newestFirst = Ids(await ListAsync());
        newestFirst.Take(2).ShouldBe([ties[1], ties[0]], "ties break by id in the direction of the sort");
        Ids(await ListAsync("?sort=createdAt")).ShouldBe([oldSent.ToString(), failedSms.ToString(), failedMail.ToString(), ties[0], ties[1]]);

        var byStatus = (await ListAsync("?sort=status"))["data"]!.AsArray().Select(i => i!["status"]!.GetValue<string>()).ToList();
        byStatus.ShouldBe([.. byStatus.Order(StringComparer.Ordinal)]);
        var paged = await ListAsync("?pageSize=2&page=3");
        paged["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(5);
        paged["data"]!.AsArray().Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("?unknown=1")]
    [InlineData("?sort=recipient")]
    [InlineData("?status=exploded")]
    [InlineData("?createdFrom=2027-01-01")]
    [InlineData("?pageSize=101")]
    public async Task An_unknown_filter_or_sort_field_or_a_bad_value_is_400(string query)
    {
        var response = await Client.GetAsync($"{Url}{query}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task A_message_shows_the_masked_recipient_and_get_returns_it_or_404()
    {
        var id = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerA, "failed", reason: "timeout", attempts: 6);

        var response = await Client.GetAsync($"{Url}/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = (await ReadJsonAsync(response))["data"]!;
        data["id"]!.GetValue<Guid>().ShouldBe(id);
        data["recipient"]!.GetValue<string>().ShouldBe("j***@o***.example");
        data["status"]!.GetValue<string>().ShouldBe("failed");
        data["attempts"]!.GetValue<int>().ShouldBe(6);
        data["reason"]!.GetValue<string>().ShouldBe("timeout");
        data["sentAt"].ShouldBeNull();
        data.AsObject().Select(p => p.Key).ShouldNotContain("toAddress");
        (await Client.GetAsync($"{Url}/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_test_message_is_202_with_a_location_arrives_in_mailpit_and_reads_sent()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);
        var to = $"ops-{Guid.NewGuid():N}@organizer.example";

        var response = await Client.PostAsJsonAsync(Url, new { channel = "email", to });

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var data = (await ReadJsonAsync(response))["data"]!;
        var id = data["id"]!.GetValue<Guid>();
        response.Headers.Location!.AbsolutePath.ShouldBe($"/api/v1/notification-messages/{id}");
        data["status"]!.GetValue<string>().ShouldBe("queued");
        data["kind"]!.GetValue<string>().ShouldBe("test");
        data["recipient"]!.GetValue<string>().ShouldNotContain(to[..8]);

        (await _mailpit.WaitForAsync(1, to, cancellationToken: TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        await MessagingTestHelpers.WaitUntilAsync(
            async () => (await ReadJsonAsync(await Client.GetAsync(response.Headers.Location)))["data"]!["status"]!.GetValue<string>() == "sent",
            "the test message to read sent");
        var sent = (await ReadJsonAsync(await Client.GetAsync($"{Url}/{id}")))["data"]!;
        sent["sentAt"].ShouldNotBeNull();
        (await NotificationTestSupport.RowsAsync(Factory, TestData.OrganizerA)).Single(r => r.Id == id).ToAddress.ShouldBeNull("the test address is cleared once sent");
    }

    [Fact]
    public async Task A_test_message_is_422_notifications_off_while_the_organizers_notifications_are_off()
    {
        var response = await Client.PostAsJsonAsync(Url, new { channel = "email", to = "ops@organizer.example" });

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await ReadJsonAsync(response);
        problem["type"]!.GetValue<string>().ShouldBe("https://api.acme-ticketing.example/problems/notifications-off");
        problem["traceId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        (await NotificationTestSupport.RowsAsync(Factory)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("fax", "ops@organizer.example")]
    [InlineData("email", "ops")]
    [InlineData("sms", "ops@organizer.example")]
    public async Task A_test_message_with_a_bad_channel_or_address_is_400(string channel, string to)
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);

        (await Client.PostAsJsonAsync(Url, new { channel, to })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Retry_of_a_failed_message_is_202_queued_with_attempts_0_and_a_second_call_is_409()
    {
        var id = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerA, "failed", reason: "attempts-exhausted", attempts: 6);

        var response = await Client.PostAsync($"{Url}/{id}/retries", content: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        response.Headers.Location!.AbsolutePath.ShouldBe($"/api/v1/notification-messages/{id}");
        var data = (await ReadJsonAsync(response))["data"]!;
        data["status"]!.GetValue<string>().ShouldBe("queued");
        data["attempts"]!.GetValue<int>().ShouldBe(0);
        data["reason"].ShouldBeNull();

        var again = await Client.PostAsync($"{Url}/{id}/retries", content: null);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadJsonAsync(again))["type"]!.GetValue<string>().ShouldBe("https://api.acme-ticketing.example/problems/notification-not-retryable");
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("skipped")]
    [InlineData("queued")]
    [InlineData("retrying")]
    public async Task Retry_of_any_other_status_is_409_notification_not_retryable_and_changes_nothing(string status)
    {
        var id = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerA, status, attempts: 2);

        var response = await Client.PostAsync($"{Url}/{id}/retries", content: null);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await ReadJsonAsync(response);
        problem["type"]!.GetValue<string>().ShouldBe("https://api.acme-ticketing.example/problems/notification-not-retryable");
        problem["status"]!.GetValue<int>().ShouldBe(409);
        problem["messageStatus"]!.GetValue<string>().ShouldBe(status);
        var row = (await NotificationTestSupport.RowsAsync(Factory, TestData.OrganizerA)).Single(r => r.Id == id);
        row.Status.ShouldBe(status);
        row.Attempts.ShouldBe(2);
    }

    [Fact]
    public async Task Another_organizers_message_is_404_for_get_and_retry()
    {
        var id = await NotificationTestSupport.InsertMessageAsync(Factory, TestData.OrganizerB, "failed");

        (await Client.GetAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Client.PostAsync($"{Url}/{id}/retries", content: null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await NotificationTestSupport.RowsAsync(Factory, TestData.OrganizerB)).Single().Status.ShouldBe("failed");
    }
}
