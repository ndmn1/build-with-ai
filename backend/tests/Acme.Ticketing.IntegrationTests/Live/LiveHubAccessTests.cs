using System.Net;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static Acme.Ticketing.IntegrationTests.Live.LiveTestSupport;

namespace Acme.Ticketing.IntegrationTests.Live;

/// <summary>
/// T079, Story 3 scenarios 4, 5 and 8, FR-1223, contracts/live-hub.md "Endpoint": who may subscribe, and to what. Statuses are read from the
/// negotiate request (the first call of every SignalR connection), so a refusal is the usual 401 or 403 problem before a connection exists.
/// </summary>
public sealed class LiveHubAccessTests(LiveFactory factory) : IntegrationTestBase(factory), IClassFixture<LiveFactory>
{
    private const string Negotiate = "/api/v1/live/negotiate?negotiateVersion=1";

    private async Task<HttpStatusCode> NegotiateAsync(string? token, string query = "")
    {
        using var client = Factory.CreateClient(token);
        using var response = await client.PostAsync(new Uri(Negotiate + query, UriKind.Relative), null);
        return response.StatusCode;
    }

    [Theory]
    [InlineData(TestTokens.OrganizerAdmin, new[] { "availability", "orders", "check-ins", "event-changes" })]
    [InlineData(TestTokens.EventManager, new[] { "availability", "orders", "check-ins", "event-changes" })]
    [InlineData(TestTokens.DoorStaff, new[] { "availability", "check-ins" })]
    public async Task A_role_connects_receives_connected_and_exactly_its_kinds(string role, string[] kinds)
    {
        await using var client = await ConnectAsync(Factory, role);
        client.Of("connected").Single().Text("serverTime").ShouldNotBeNull();
        var sender = Factory.Services.GetRequiredService<ILiveSender>();
        foreach (var kind in LiveKinds.All)
        {
            (await sender.SendAsync(Update(TestData.OrganizerA, kind.Name), CancellationToken.None)).ShouldBe(LiveSendResult.Sent);
        }

        await BarrierAsync(Factory, TestData.OrganizerA, client);

        client.Messages.Select(m => m.Method).Where(m => m is not ("connected" or "resync")).Order().ShouldBe(kinds.Order());
    }

    [Fact]
    public async Task An_attendee_has_no_live_permission_and_is_refused_with_403()
    {
        (await NegotiateAsync(TestTokens.Attendee(1, TestData.OrganizerA))).ShouldBe(HttpStatusCode.Forbidden);
        await Should.ThrowAsync<HttpRequestException>(() => LiveClient.For(Factory, TestTokens.Attendee(1, TestData.OrganizerA)).ConnectAsync());
    }

    [Fact]
    public async Task A_role_with_no_recognised_permission_is_refused_with_403() =>
        (await NegotiateAsync(TestTokens.WithRoles("somebody"))).ShouldBe(HttpStatusCode.Forbidden);

    [Fact]
    public async Task No_token_gets_401()
    {
        (await NegotiateAsync(null)).ShouldBe(HttpStatusCode.Unauthorized);
        var ex = await Should.ThrowAsync<HttpRequestException>(() => LiveClient.For(Factory, null).ConnectAsync());
        ex.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_expired_token_gets_401() => (await NegotiateAsync(TestTokens.Expired())).ShouldBe(HttpStatusCode.Unauthorized);

    [Fact]
    public async Task A_wrong_audience_a_wrong_signature_and_a_wrong_issuer_get_401()
    {
        (await NegotiateAsync(TestTokens.WrongAudience())).ShouldBe(HttpStatusCode.Unauthorized);
        (await NegotiateAsync(TestTokens.WronglySigned())).ShouldBe(HttpStatusCode.Unauthorized);
        (await NegotiateAsync(TestTokens.WrongIssuer())).ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_suspended_organizer_gets_403()
    {
        await TestData.SetOrganizerStatusAsync(Factory.ConnectionString, TestData.OrganizerA, "Suspended");

        (await NegotiateAsync(TestTokens.DefaultAdmin())).ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_token_without_exactly_one_organizer_gets_403()
    {
        (await NegotiateAsync(TestTokens.WithoutTenant())).ShouldBe(HttpStatusCode.Forbidden);
        (await NegotiateAsync(TestTokens.WithTenants(TestData.OrganizerA.ToString(), TestData.OrganizerB.ToString()))).ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_query_string_token_is_refused_unless_the_setting_allows_it()
    {
        var token = Uri.EscapeDataString(TestTokens.DefaultAdmin());

        (await NegotiateAsync(null, "&access_token=" + token)).ShouldBe(HttpStatusCode.Unauthorized);

        using var allowing = NewFactory(Settings(("Live:AllowQueryStringToken", "true")));
        using var client = allowing.CreateClient();
        using var accepted = await client.PostAsync(new Uri(Negotiate + "&access_token=" + token, UriKind.Relative), null);
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Only for the hub path: another route never reads it.
        using var other = await client.GetAsync(new Uri("/api/v1/events?access_token=" + token, UriKind.Relative));
        other.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_connection_closes_when_its_token_expires()
    {
        using var shortSkew = NewFactory(Settings(("Identity:ClockSkewSeconds", "0")));
        var token = TestTokens.Create(new TestTokens.TokenSpec { Lifetime = TimeSpan.FromSeconds(3) });
        await using var client = LiveClient.For(shortSkew, token);
        await client.ConnectAsync();
        await client.WaitForAsync("connected");
        client.Closed.IsCompleted.ShouldBeFalse();

        await client.Closed.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        client.Closed.IsCompleted.ShouldBeTrue();
    }

    [Fact]
    public async Task While_live_updates_are_off_a_signed_in_caller_gets_503_and_an_anonymous_one_401()
    {
        using var off = NewFactory(MessagingTestHelpers.MemorySettings(true));
        using var signedIn = off.CreateClient(TestTokens.DefaultAdmin());
        using var response = await signedIn.PostAsync(new Uri(Negotiate, UriKind.Relative), null);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
        problem["type"]!.GetValue<string>().ShouldEndWith("/live-updates-unavailable");
        problem["status"]!.GetValue<int>().ShouldBe(503);
        problem["traceId"].ShouldNotBeNull();

        using var anonymous = off.CreateClient();
        using var refused = await anonymous.PostAsync(new Uri(Negotiate, UriKind.Relative), null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
