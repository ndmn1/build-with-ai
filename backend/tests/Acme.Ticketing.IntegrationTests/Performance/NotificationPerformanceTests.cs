using System.Diagnostics;
using System.Net;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Notifications;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-1203 and SC-1205 (feature 012, T065), local only. First: with events and notifications on and the SMTP provider down, the p95 of a purchase,
/// a payment and a check-in is at most 10 % above the same calls with everything off (the request path adds one INSERT per recorded event); the
/// two hosts run side by side on one database and the calls alternate between them, so machine noise hits both alike. Second: the time from a
/// payment to the message in Mailpit, 99 % within one minute. Run with <c>dotnet test --filter "Category=Performance"</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class NotificationPerformanceTests : IAsyncLifetime
{
    private const int Warmup = 30;
    private const int Rounds = 250;
    private const double AllowedRatio = 1.10;

    private readonly List<IAsyncDisposable> _disposables = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var disposable in _disposables)
        {
            await disposable.DisposeAsync();
        }

        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task With_events_and_notifications_on_and_the_provider_down_the_request_p95_is_at_most_ten_percent_above_off()
    {
        await PostgresFixture.Current.EnsureMailpitAsync();
        var proxy = new TcpFaultProxy("127.0.0.1", PostgresFixture.Current.MailpitSmtpPort);
        _disposables.Add(proxy);
        proxy.Cut();

        // Four hosts side by side on one database in the order off, on, on, off. A host's speed drifts with its position (measured: about
        // 4 ms per position at the median, whatever its settings), so each setting gets two positions that average out, and the order of the
        // hosts rotates every round.
        var hosts = new List<Host>
        {
            new("off-1", false, NotificationTestSupport.NewFactory(new Dictionary<string, string?>())),
            new("on-1", true, NotificationTestSupport.NewFactory(NotificationTestSupport.Settings(proxy.Port))),
            new("on-2", true, NotificationTestSupport.NewFactory(NotificationTestSupport.Settings(proxy.Port))),
            new("off-2", false, NotificationTestSupport.NewFactory(new Dictionary<string, string?>())),
        };
        foreach (var host in hosts)
        {
            _disposables.Add(host.Factory);
            host.Factory.CreateClient().Dispose();
        }

        await hosts[0].Factory.ResetDatabaseAsync();
        await NotificationTestSupport.SaveSettingsAsync(hosts[1].Factory, TestData.OrganizerA);
        foreach (var host in hosts)
        {
            await host.ArrangeAsync();
        }

        for (var i = 0; i < Warmup + Rounds; i++)
        {
            for (var k = 0; k < hosts.Count; k++)
            {
                await hosts[(i + k) % hosts.Count].RunOnceAsync(i >= Warmup);
            }
        }

        var off = new Samples();
        var on = new Samples();
        foreach (var host in hosts)
        {
            (host.NotificationsOn ? on : off).Add(host.Times);
        }

        var report = new List<string>();
        foreach (var (name, offSamples, onSamples) in new[] { ("purchase", off.Place, on.Place), ("payment", off.Pay, on.Pay), ("check-in", off.CheckIn, on.CheckIn) })
        {
            var offP95 = P95(offSamples);
            var onP95 = P95(onSamples);
            report.Add($"{name}: off p95 {offP95.TotalMilliseconds:F1} ms, on p95 {onP95.TotalMilliseconds:F1} ms, ratio {onP95 / offP95:F2}");
        }

        report.Add("per host purchase p95 " + string.Join(", ", hosts.Select(h => $"{h.Name} {P95(h.Times.Place).TotalMilliseconds:F1} ms")));
        var line = $"SC-1203/SC-1205 request path, {Rounds} rounds per host, two hosts per setting, provider down: " + string.Join("; ", report);
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        P95(on.Place).ShouldBeLessThanOrEqualTo(P95(off.Place) * AllowedRatio, line);
        P95(on.Pay).ShouldBeLessThanOrEqualTo(P95(off.Pay) * AllowedRatio, line);
        P95(on.CheckIn).ShouldBeLessThanOrEqualTo(P95(off.CheckIn) * AllowedRatio, line);
    }

    [Fact]
    public async Task Ninety_nine_percent_of_confirmations_reach_the_mailbox_within_one_minute()
    {
        await PostgresFixture.Current.EnsureMailpitAsync();
        var factory = NotificationTestSupport.NewFactory(NotificationTestSupport.Settings());
        _disposables.Add(factory);
        factory.CreateClient().Dispose();
        await factory.ResetDatabaseAsync();
        await NotificationTestSupport.SaveSettingsAsync(factory, TestData.OrganizerA);
        using var mailpit = new MailpitClient(PostgresFixture.Current.MailpitApiUrl);
        using var scenario = new NotificationScenario(factory);
        var attendee = scenario.Attendee();
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync(100_000);

        var latencies = new List<TimeSpan>();
        for (var i = 0; i < 60; i++)
        {
            var email = $"latency-{i}@example.test";
            var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 1, email);
            await scenario.PayAsync(attendee, orderId);
            var paid = Stopwatch.StartNew();
            var arrived = false;
            while (paid.Elapsed < TimeSpan.FromMinutes(2) && !arrived)
            {
                arrived = await mailpit.CountAsync(email) > 0;
                if (!arrived)
                {
                    await Task.Delay(25);
                }
            }

            latencies.Add(paid.Elapsed);
        }

        var ordered = latencies.Order().ToList();
        var p99 = ordered[(int)Math.Ceiling(ordered.Count * 0.99) - 1];
        var p50 = ordered[ordered.Count / 2];
        var line = $"Payment to mailbox, {ordered.Count} confirmations: p50 {p50.TotalMilliseconds:F0} ms, p99 {p99.TotalMilliseconds:F0} ms, max {ordered[^1].TotalMilliseconds:F0} ms";
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        p99.ShouldBeLessThan(TimeSpan.FromMinutes(1));
    }

    private static TimeSpan P95(List<TimeSpan> samples)
    {
        var ordered = samples.Order().ToList();
        return ordered[(int)Math.Ceiling(ordered.Count * 0.95) - 1];
    }

    private sealed class Host(string name, bool notificationsOn, ApiFactory factory)
    {
        private readonly NotificationScenario _scenario = new(factory);
        private HttpClient _attendee = null!;
        private Guid _eventId;
        private Guid _typeId;

        public string Name { get; } = name;

        public bool NotificationsOn { get; } = notificationsOn;

        public ApiFactory Factory { get; } = factory;

        public Samples Times { get; } = new();

        public async Task ArrangeAsync()
        {
            _attendee = _scenario.Attendee();
            (_eventId, _typeId) = await _scenario.ArrangeLiveAsync(100_000);
        }

        public async Task RunOnceAsync(bool record)
        {
            var watch = Stopwatch.StartNew();
            var place = await _scenario.PlaceResponseAsync(_attendee, _eventId, _typeId, 1);
            var body = await place.Content.ReadAsStringAsync();
            watch.Stop();
            place.StatusCode.ShouldBe(HttpStatusCode.Created, body);
            if (record)
            {
                Times.Place.Add(watch.Elapsed);
            }

            var orderId = System.Text.Json.Nodes.JsonNode.Parse(body)!["data"]!["id"]!.GetValue<Guid>();

            watch.Restart();
            var pay = await _scenario.PayResponseAsync(_attendee, orderId);
            await pay.Content.ReadAsByteArrayAsync();
            watch.Stop();
            pay.StatusCode.ShouldBe(HttpStatusCode.OK);
            if (record)
            {
                Times.Pay.Add(watch.Elapsed);
            }

            var code = (await NotificationTestSupport.TicketCodesAsync(Factory, orderId))[0];
            watch.Restart();
            var checkIn = await _scenario.CheckInResponseAsync(_eventId, code);
            await checkIn.Content.ReadAsByteArrayAsync();
            watch.Stop();
            checkIn.StatusCode.ShouldBe(HttpStatusCode.Created);
            if (record)
            {
                Times.CheckIn.Add(watch.Elapsed);
            }
        }
    }

    private sealed class Samples
    {
        public List<TimeSpan> Place { get; } = [];

        public List<TimeSpan> Pay { get; } = [];

        public List<TimeSpan> CheckIn { get; } = [];

        public void Add(Samples other)
        {
            Place.AddRange(other.Place);
            Pay.AddRange(other.Pay);
            CheckIn.AddRange(other.CheckIn);
        }
    }
}
