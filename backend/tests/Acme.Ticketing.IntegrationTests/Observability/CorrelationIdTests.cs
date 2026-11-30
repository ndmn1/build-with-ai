using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;

namespace Acme.Ticketing.IntegrationTests.Observability;

/// <summary>US6-1, US6-2, SC-006, FR-008: correlation IDs on responses, logs and outbound calls.</summary>
public sealed class CorrelationIdTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string Header = "X-Correlation-ID";

    [Theory]
    [InlineData("demo-123")]
    [InlineData("A.b_c:d-0")]
    [InlineData("0193f1d27c4a7b3e9a513d2f8e6b1c40")]
    public async Task A_valid_caller_id_is_echoed(string correlationId)
    {
        var response = await SendAsync("/health/live", correlationId);

        CorrelationIdOf(response).ShouldBe(correlationId);
    }

    [Fact]
    public async Task A_missing_id_is_generated()
    {
        var response = await Client.GetAsync("/api/v1/events");

        CorrelationIdOf(response).ShouldMatch("^[0-9a-f]{32}$");
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("<script>")]
    [InlineData("line\\nbreak")]
    [InlineData("ünïcode")]
    public async Task An_unsafe_id_is_replaced(string correlationId)
    {
        var response = await SendAsync("/api/v1/events", correlationId);

        CorrelationIdOf(response).ShouldMatch("^[0-9a-f]{32}$");
    }

    [Fact]
    public async Task An_id_over_128_characters_is_replaced()
    {
        var response = await SendAsync("/api/v1/events", new string('a', 129));

        CorrelationIdOf(response).ShouldMatch("^[0-9a-f]{32}$");
        CorrelationIdOf(await SendAsync("/api/v1/events", new string('a', 128))).ShouldBe(new string('a', 128));
    }

    [Fact]
    public async Task Every_log_event_written_for_a_request_carries_its_correlation_id()
    {
        const string correlationId = "trace-me-42";
        Factory.Logs.Clear();

        // A failing request writes at least the error line and the access line.
        var response = await SendAsync($"/api/v1/events/{Guid.CreateVersion7()}", correlationId);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Tests run one at a time, so everything captured since Clear() belongs to this request.
        var events = await Factory.Logs.WaitForAsync(all => all.Any(IsRequestLog));
        events.Count.ShouldBeGreaterThanOrEqualTo(2, string.Join(" || ", events.Select(e => $"{e.Level} {e.MessageTemplate.Text} {string.Join(",", e.Properties.Keys)}")));
        foreach (var logEvent in events)
        {
            logEvent.Properties.TryGetValue("CorrelationId", out var value).ShouldBeTrue(logEvent.RenderMessage());
            value!.ToString().ShouldBe($"\"{correlationId}\"");
        }
    }

    [Fact]
    public async Task Outbound_http_calls_forward_the_correlation_id()
    {
        var stub = new RecordingHandler();
        await using var outbound = new ApiFactory(new ApiFactoryOptions
        {
            ConfigureServices = services => services
                .AddHttpClient(TestOnlyController.OutboundClientName)
                .ConfigurePrimaryHttpMessageHandler(() => stub),
        });
        using var client = outbound.CreateClient(TestTokens.DefaultAdmin());
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/test/outbound");
        request.Headers.Add(Header, "outbound-7");

        (await client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.OK);

        stub.CorrelationIds.ShouldBe(["outbound-7"]);
    }

    private static bool IsRequestLog(LogEvent e) =>
        e.Properties.TryGetValue("SourceContext", out var source) && source.ToString().Contains("RequestLoggingMiddleware", StringComparison.Ordinal);

    private async Task<HttpResponseMessage> SendAsync(string path, string correlationId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation(Header, correlationId);
        return await Client.SendAsync(request);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> CorrelationIds { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CorrelationIds.AddRange(request.Headers.TryGetValues(Header, out var values) ? values : ["<none>"]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }
}
