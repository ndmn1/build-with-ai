using System.Diagnostics.Metrics;
using Acme.Ticketing.Application.Live;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Live;

/// <summary>A host with events and live updates on (Memory transport, no backplane), whatever <c>ACME_TEST_MESSAGING</c> says.</summary>
public sealed class LiveFactory : ApiFactory
{
    public LiveFactory()
        : base(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = LiveTestSupport.Settings() })
    {
    }
}

/// <summary>Settings and helpers of the live update tests (feature 012 US3).</summary>
public static class LiveTestSupport
{
    /// <summary>Events and live updates on, the Memory transport, no backplane, fast retries. Later pairs win.</summary>
    public static Dictionary<string, string?> Settings(params (string Key, string? Value)[] more)
    {
        var settings = MessagingTestHelpers.MemorySettings(true);
        settings["Live:Enabled"] = "true";
        settings["Live:Backplane:Provider"] = "None";
        settings["Live:SendTimeoutMilliseconds"] = "1000";
        foreach (var (key, value) in more)
        {
            settings[key] = value;
        }

        return settings;
    }

    public static ApiFactory NewFactory(IReadOnlyDictionary<string, string?> settings) =>
        new(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = settings });

    public static string Token(string role, Guid? tenant = null, string? user = null) =>
        TestTokens.For(user ?? role + "-user", tenant ?? TestData.OrganizerA, [role]);

    public static async Task<LiveClient> ConnectAsync(ApiFactory factory, string role, Guid? tenant = null, string? user = null)
    {
        var client = LiveClient.For(factory, Token(role, tenant, user));
        await client.ConnectAsync();
        await client.WaitForAsync("connected");
        return client;
    }

    /// <summary>
    /// Sends one update of every kind and then a <c>resync</c> straight through the sender, and waits for the <c>resync</c> on each client:
    /// the groups of one organizer are written in order, so what a client has received by then is everything it was sent.
    /// </summary>
    public static async Task BarrierAsync(ApiFactory factory, Guid tenant, params LiveClient[] clients)
    {
        var sender = factory.Services.GetRequiredService<ILiveSender>();
        var before = clients.Select(c => c.Of("resync").Count).ToList();
        (await sender.SendResyncAsync(tenant, DateTimeOffset.UtcNow, CancellationToken.None)).ShouldBe(LiveSendResult.Sent);
        for (var i = 0; i < clients.Length; i++)
        {
            await clients[i].WaitForAsync("resync", before[i] + 1);
        }
    }

    public static LiveUpdate Update(Guid tenant, string kind, int admitted = 1, Guid? eventId = null, Guid? ticketTypeId = null)
    {
        var id = eventId ?? Guid.Parse("0193f1d2-0000-7000-8000-0000000000e1");
        object payload = kind switch
        {
            LiveKinds.Availability => new AvailabilityPayload(id, DateTimeOffset.UtcNow, [new TicketTypeFigure(ticketTypeId ?? Guid.Empty, admitted, 0, 100 - admitted)]),
            LiveKinds.Orders => new OrdersPayload(id, DateTimeOffset.UtcNow, Guid.NewGuid(), "paid", admitted),
            LiveKinds.CheckIns => new CheckInsPayload(id, DateTimeOffset.UtcNow, admitted),
            _ => new EventChangesPayload(id, DateTimeOffset.UtcNow, ["title"]),
        };
        return new LiveUpdate(tenant, kind, id, ticketTypeId, payload);
    }

    /// <summary>Records the values of one counter of the live meter, by its tags.</summary>
    public sealed class LiveCounters : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<(string Name, long Value, string Tag)> _values = [];

        public LiveCounters()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == LiveTelemetry.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                var tag = string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"));
                lock (_values)
                {
                    _values.Add((instrument.Name, value, tag));
                }
            });
            _listener.Start();
        }

        /// <summary>The sum of the measurements of <paramref name="name"/> with a tag that equals <paramref name="tag"/> (any tag when null).</summary>
        public long Sum(string name, string? tag = null)
        {
            lock (_values)
            {
                return _values.Where(v => v.Name == name && (tag is null || v.Tag == tag)).Sum(v => v.Value);
            }
        }

        public bool Seen(string name)
        {
            lock (_values)
            {
                return _values.Exists(v => v.Name == name);
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    public static NotificationScenario Scenario(ApiFactory factory) => new(factory);
}
