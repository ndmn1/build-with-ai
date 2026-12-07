using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// TST-04 (T095): for each of the 10 notification operations, no token is 401, the roles <c>event-manager</c>, <c>door-staff</c> and
/// <c>attendee</c> are 403, another organizer's resource is 404 and a suspended organizer gets the usual 403 problem. The same 10 rows are
/// in the table of <c>AuthorizationMatrixTests</c>, which also checks that no endpoint is missing from it.
/// </summary>
public sealed class NotificationsAuthorizationMatrixTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static readonly (string Method, string Path)[] Operations =
    [
        ("GET", "/api/v1/notification-settings"),
        ("PUT", "/api/v1/notification-settings"),
        ("GET", "/api/v1/alert-preferences"),
        ("GET", "/api/v1/alert-preferences/{userId}"),
        ("PUT", "/api/v1/alert-preferences/{userId}"),
        ("DELETE", "/api/v1/alert-preferences/{userId}"),
        ("GET", "/api/v1/notification-messages"),
        ("GET", "/api/v1/notification-messages/{id}"),
        ("POST", "/api/v1/notification-messages"),
        ("POST", "/api/v1/notification-messages/{id}/retries"),
    ];

    public static TheoryData<string, string> AllOperations
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var (method, path) in Operations)
            {
                data.Add(method, path);
            }

            return data;
        }
    }

    public static TheoryData<string, string> ItemOperationsWithA404()
    {
        var data = new TheoryData<string, string>();
        foreach (var (method, path) in Operations.Where(o => o.Path.Contains('{', StringComparison.Ordinal) && !(o.Method == "PUT" && o.Path.Contains("alert-preferences", StringComparison.Ordinal))))
        {
            data.Add(method, path);
        }

        return data;
    }

    public static TheoryData<string, string, string> ForbiddenRoles
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (var (method, path) in Operations)
            {
                foreach (var role in new[] { TestTokens.EventManager, TestTokens.DoorStaff, TestTokens.AttendeeRole })
                {
                    data.Add(method, path, role);
                }
            }

            return data;
        }
    }

    private async Task<(string UserId, Guid MessageId)> ArrangeAsync(Guid organizer)
    {
        var userId = Guid.CreateVersion7().ToString("D");
        await NotificationTestSupport.SaveAlertAsync(Factory, organizer, userId, "matrix@organizer.example", "order-paid");
        return (userId, await NotificationTestSupport.InsertMessageAsync(Factory, organizer, "failed"));
    }

    private static HttpRequestMessage Request(string method, string path, (string UserId, Guid MessageId) items)
    {
        var url = path.Replace("{userId}", items.UserId, StringComparison.Ordinal).Replace("{id}", items.MessageId.ToString(), StringComparison.Ordinal);
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(path switch
            {
                "/api/v1/notification-settings" => new { enabled = true, language = "en", attendeeConfirmations = new { email = true, sms = false }, version = 0 },
                _ when path.StartsWith("/api/v1/alert-preferences/", StringComparison.Ordinal) =>
                    new { email = "matrix@organizer.example", version = 1, subscriptions = new[] { new { kind = "order-paid", channel = "email" } } },
                "/api/v1/notification-messages" => new { channel = "email", to = "matrix@organizer.example" },
                _ => (object)new { },
            });
        }

        return request;
    }

    [Theory]
    [MemberData(nameof(AllOperations))]
    public async Task No_token_gets_401(string method, string path)
    {
        var items = await ArrangeAsync(TestData.OrganizerA);

        using var request = Request(method, path, items);

        (await AnonymousClient.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(ForbiddenRoles))]
    public async Task A_role_without_the_permission_gets_403(string method, string path, string role)
    {
        var items = await ArrangeAsync(TestData.OrganizerA);
        var caller = ClientFor("lacking", TestData.OrganizerA, [role]);

        using var request = Request(method, path, items);
        var response = await caller.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [MemberData(nameof(ItemOperationsWithA404))]
    public async Task Another_organizers_resource_gets_404(string method, string path)
    {
        var items = await ArrangeAsync(TestData.OrganizerA);
        var callerB = ClientFor("bob", TestData.OrganizerB, [TestTokens.OrganizerAdmin]);

        using var request = Request(method, path, items);

        (await callerB.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Another_organizers_put_of_the_same_user_id_creates_its_own_preference_and_leaves_the_first()
    {
        var items = await ArrangeAsync(TestData.OrganizerA);
        var callerB = ClientFor("bob", TestData.OrganizerB, [TestTokens.OrganizerAdmin]);

        using var request = Request("PUT", "/api/v1/alert-preferences/{userId}", items);
        request.Content = JsonContent.Create(new { email = "b@organizer.example", version = 0, subscriptions = new[] { new { kind = "order-paid", channel = "email" } } });

        (await callerB.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var mine = await ReadJsonAsync(await Client.GetAsync($"/api/v1/alert-preferences/{items.UserId}"));
        mine["data"]!["email"]!.GetValue<string>().ShouldBe("m***@o***.example");
    }

    [Theory]
    [MemberData(nameof(AllOperations))]
    public async Task A_suspended_organizer_gets_the_usual_403_problem(string method, string path)
    {
        var items = await ArrangeAsync(TestData.OrganizerA);
        await TestData.SetOrganizerStatusAsync(Factory.ConnectionString, TestData.OrganizerA, "Suspended");

        using var request = Request(method, path, items);
        var response = await Client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        (await ReadJsonAsync(response))["status"]!.GetValue<int>().ShouldBe(403);
    }
}
