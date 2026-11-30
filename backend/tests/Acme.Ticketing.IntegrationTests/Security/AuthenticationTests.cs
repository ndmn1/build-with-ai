using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// US1 (FR-101–FR-104, FR-125): every /api/v1 operation needs a valid credential from the configured
/// provider; refusals are 401 ProblemDetails that reveal nothing about the token; the signed-in user is the actor.
/// </summary>
public sealed class AuthenticationTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    public static TheoryData<string> RejectedCredentials { get; } =
    [
        "expired",
        "wrong-signature",
        "wrong-issuer",
        "wrong-audience",
        "no-sub",
        "long-sub",
        "not-a-jwt",
    ];

    public static TheoryData<string, string> EventOperations { get; } = new()
    {
        { "GET", "/api/v1/events" },
        { "POST", "/api/v1/events" },
        { "GET", "/api/v1/events/{id}" },
        { "PUT", "/api/v1/events/{id}" },
        { "DELETE", "/api/v1/events/{id}" },
    };

    [Theory]
    [MemberData(nameof(EventOperations))]
    public async Task Every_event_operation_without_a_credential_gets_401_and_changes_nothing(string method, string path)
    {
        var existing = await TestData.InsertEventAsync(Factory.ConnectionString, title: "Untouched");

        using var request = EventRequest(method, path, existing);
        var response = await AnonymousClient.SendAsync(request);

        await ShouldBeUnauthorizedAsync(response, tokenSent: false);
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(1);
        var row = await TestData.ReadEventAsync(Factory.ConnectionString, existing);
        row!.Title.ShouldBe("Untouched");
        row.IsDeleted.ShouldBeFalse();
        row.Version.ShouldBe(1);
    }

    [Theory]
    [MemberData(nameof(RejectedCredentials))]
    public async Task A_rejected_credential_gets_401_with_invalid_token_and_no_details(string kind)
    {
        var token = TokenOf(kind);

        using var client = Factory.CreateClient(token);
        var response = await client.PostAsJsonAsync("/api/v1/events", NewEventBody());

        await ShouldBeUnauthorizedAsync(response, tokenSent: true);
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(0);
        var body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain(token);
        body.ShouldNotContain("IDX", Case.Sensitive);
    }

    [Theory]
    [MemberData(nameof(RejectedCredentials))]
    public async Task A_rejected_credential_is_refused_on_reads_too(string kind)
    {
        using var client = Factory.CreateClient(TokenOf(kind));

        var response = await client.GetAsync("/api/v1/events");

        await ShouldBeUnauthorizedAsync(response, tokenSent: true);
    }

    [Fact]
    public async Task A_subject_of_100_characters_is_accepted()
    {
        using var client = Factory.CreateClient(TestTokens.WithSubjectOfLength(100));

        (await client.GetAsync("/api/v1/events")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_answer_without_a_credential(string path)
    {
        (await AnonymousClient.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_service_starts_and_is_ready_when_the_identity_provider_is_unreachable()
    {
        await using var unreachable = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["Authentication:Schemes:Bearer:Authority"] = "https://identity.unreachable.invalid/realms/acme",
            },
        });
        using var client = unreachable.CreateClient();

        (await client.GetAsync("/health/ready")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/health/live")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Create_and_update_record_the_signed_in_user_as_actor()
    {
        var ada = ClientFor("ada", ApiFactory.DefaultTenantId, [TestTokens.EventManager], "Ada Lovelace");
        var grace = ClientFor("grace", ApiFactory.DefaultTenantId, [TestTokens.EventManager]);

        var created = await ReadJsonAsync(await ada.PostAsJsonAsync("/api/v1/events", NewEventBody()));
        var id = created["data"]!["id"]!.GetValue<Guid>();
        created["data"]!["createdBy"]!.GetValue<string>().ShouldBe("ada");
        created["data"]!["updatedBy"]!.GetValue<string>().ShouldBe("ada");

        var start = DateTimeOffset.UtcNow.AddDays(40);
        var updated = await grace.PutAsJsonAsync($"/api/v1/events/{id}", new
        {
            title = "Renamed",
            description = (string?)null,
            startsAt = start,
            endsAt = start.AddHours(2),
            version = 1,
        });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = (await ReadJsonAsync(updated))["data"]!;
        data["createdBy"]!.GetValue<string>().ShouldBe("ada");
        data["updatedBy"]!.GetValue<string>().ShouldBe("grace");
    }

    [Fact]
    public async Task A_token_valid_when_the_request_starts_is_honoured_until_the_request_ends()
    {
        await using var noSkew = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { ["Identity:ClockSkewSeconds"] = "0" },
        });
        var token = TestTokens.Create(new TestTokens.TokenSpec { UserId = "brief", Lifetime = TimeSpan.FromSeconds(3) });
        using var client = noSkew.CreateClient(token);

        // The token expires while the request is still running.
        var response = await client.GetAsync("/api/test-auth/whoami?delayMs=4000");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(response))["data"]!["userId"]!.GetValue<string>().ShouldBe("brief");
        (await client.GetAsync("/api/test-auth/whoami")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static string TokenOf(string kind) => kind switch
    {
        "expired" => TestTokens.Expired(),
        "wrong-signature" => TestTokens.WronglySigned(),
        "wrong-issuer" => TestTokens.WrongIssuer(),
        "wrong-audience" => TestTokens.WrongAudience(),
        "no-sub" => TestTokens.WithoutSubject(),
        "long-sub" => TestTokens.WithSubjectOfLength(101),
        "not-a-jwt" => "not-a-jwt",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static HttpRequestMessage EventRequest(string method, string path, Guid id)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path.Replace("{id}", id.ToString(), StringComparison.Ordinal));
        if (method is "POST" or "PUT")
        {
            var start = DateTimeOffset.UtcNow.AddDays(10);
            request.Content = JsonContent.Create(new { title = "Changed", startsAt = start, endsAt = start.AddHours(1), version = 1 });
        }

        return request;
    }

    private static object NewEventBody()
    {
        var start = DateTimeOffset.UtcNow.AddDays(30);
        return new { title = "Spring Jazz Night", startsAt = start, endsAt = start.AddHours(3) };
    }

    private static async Task ShouldBeUnauthorizedAsync(HttpResponseMessage response, bool tokenSent)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();

        var challenge = response.Headers.WwwAuthenticate.ShouldHaveSingleItem();
        challenge.Scheme.ShouldBe("Bearer");
        if (tokenSent)
        {
            challenge.Parameter.ShouldBe("error=\"invalid_token\"");
        }
        else
        {
            challenge.Parameter.ShouldBeNull();
        }

        var problem = await ReadJsonAsync(response);
        problem["status"]!.GetValue<int>().ShouldBe(401);
        problem["traceId"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        problem["correlationId"]!.GetValue<string>().ShouldBe(CorrelationIdOf(response));
        problem["detail"].ShouldBeNull();
    }
}
