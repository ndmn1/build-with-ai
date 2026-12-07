using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Performance;

/// <summary>
/// SC-1201 (feature 012 T041): 1 000 mixed business changes (purchases, payments, cancellations, refunds, expiries, check-ins, event changes) while the
/// workers of the service (outbox relay and consumers, RabbitMQ transport) are stopped and restarted at random and the API copy itself is restarted now
/// and then. Every successful change has exactly one recorded event, every event reaches the recording consumer once, and no event exists for a failed
/// change. Local only; run with <c>dotnet test --filter "FullyQualifiedName~EventsSoakTests"</c>. The numbers go to the test output and to
/// <c>soak-last-run.txt</c> beside the test assembly.
/// </summary>
[Trait("Category", "Performance")]
public sealed class EventsSoakTests : IAsyncLifetime
{
    private static readonly int Changes = int.TryParse(Environment.GetEnvironmentVariable("ACME_SOAK_CHANGES"), out var n) && n > 0 ? n : 1000;
    private const string SuccessToken = "tok_sandbox_success";

    private readonly Dictionary<string, HttpClient> _clients = [];
    private readonly Dictionary<string, int> _expected = [];
    private readonly Random _random = new(20261206);
    private readonly RecordingConsumer _consumer = new("soak" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<ApiFactory> _retired = [];

    private Dictionary<string, string?> _settings = [];
    private ApiFactory _api = null!;
    private ApiFactory? _workers;
    private int _workerStarts;
    private int _workerStops;
    private int _apiRestarts;
    private int _failedAttempts;
    private int _version;
    private readonly Dictionary<Guid, (string Starts, string Ends)> _stored = [];

    public async ValueTask InitializeAsync()
    {
        var rabbit = await PostgresFixture.Current.EnsureRabbitMqAsync();
        _settings = MessagingTestHelpers.MemorySettings(workers: false, ("Messaging:Provider", "RabbitMq"), ("Messaging:RabbitMq:ConnectionString", rabbit));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }

        if (_workers is not null)
        {
            await _workers.DisposeAsync();
        }

        await _api.DisposeAsync();
        foreach (var retired in _retired)
        {
            await retired.DisposeAsync();
        }

        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private ApiFactory NewApi(bool reset = false) => new(new ApiFactoryOptions
    {
        MessagingMode = MessagingTestMode.Off,
        Settings = _settings,
        ConnectionString = reset ? null : _api.ConnectionString,
        ConfigureServices = services => services.Register(_consumer),
    });

    private HttpClient Client(string token)
    {
        if (!_clients.TryGetValue(token, out var client))
        {
            client = _api.CreateClient(token);
            _clients[token] = client;
        }

        return client;
    }

    private HttpClient Attendee(int n) => Client(TestTokens.Attendee(n, TestData.OrganizerA));

    private HttpClient Admin() => Client(TestTokens.DefaultAdmin());

    private HttpClient Door(int n) => Client(TestTokens.DoorStaffUser($"door-{n}"));

    private void Expect(string type, Guid subject) => _expected[$"{type}:{subject}"] = _expected.GetValueOrDefault($"{type}:{subject}") + 1;

    private static Dictionary<string, object?> PlaceBody(Guid eventId, (Guid TicketTypeId, int Quantity) line) => new()
    {
        ["eventId"] = eventId,
        ["buyerName"] = "Ada Attendee",
        ["buyerEmail"] = "ada@example.com",
        ["lines"] = new List<Dictionary<string, object?>> { new() { ["ticketTypeId"] = line.TicketTypeId, ["quantity"] = line.Quantity } },
    };

    private static HttpRequestMessage Post(string url, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private static async Task<JsonNode> DataAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(expected, text);
        return JsonNode.Parse(text)!["data"]!;
    }

    private async Task RestartApiAsync()
    {
        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }

        _clients.Clear();
        var old = _api;
        _api = NewApi();
        _api.CreateClient().Dispose();
        await old.DisposeAsync();
        _apiRestarts++;
    }

    private Task StartWorkersAsync()
    {
        _workers = new ApiFactory(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            Settings = new Dictionary<string, string?>(_settings) { ["Messaging:WorkersEnabled"] = "true" },
            ConnectionString = _api.ConnectionString,
            ConfigureServices = services => services.Register(_consumer),
        });
        _workers.CreateClient().Dispose();
        _workerStarts++;
        return Task.CompletedTask;
    }

    private async Task StopWorkersAsync()
    {
        if (_workers is { } workers)
        {
            _workers = null;
            await workers.DisposeAsync();
            _workerStops++;
        }
    }

    [Fact]
    public async Task One_thousand_changes_with_restarts_record_every_event_once_and_deliver_each_to_the_consumer_once()
    {
        _api = new ApiFactory(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            Settings = _settings,
            ConfigureServices = services => services.Register(_consumer),
        });
        _api.CreateClient().Dispose();
        await _api.ResetDatabaseAsync();
        await StartWorkersAsync();

        var cs = _api.ConnectionString;
        var events = new List<(Guid Id, Guid TypeId, int Version)>();
        for (var i = 0; i < 3; i++)
        {
            var id = await TestData.InsertEventAsync(cs, title: $"Soak {i}", startsAt: DateTimeOffset.UtcNow.AddHours(-1), endsAt: DateTimeOffset.UtcNow.AddHours(2));
            events.Add((id, await TestData.InsertTicketTypeAsync(cs, id, quantity: 100_000), 1));
            var stored = await DataAsync(await Admin().GetAsync($"/api/v1/events/{id}"), HttpStatusCode.OK);
            _stored[id] = (stored["startsAt"]!.GetValue<string>(), stored["endsAt"]!.GetValue<string>());
        }

        var awaiting = new List<(Guid OrderId, int Attendee)>();
        var cancelled = new List<(Guid OrderId, int Attendee)>();
        var refundable = new List<Guid>();
        var tickets = new Queue<(Guid EventId, string Code, Guid TicketId)>();
        var changes = 0;
        var restartWorkersAtChange = 0;
        var stopwatch = Stopwatch.StartNew();
        var attendeeNumber = 0;

        while (changes < Changes)
        {
            if (_random.Next(40) == 0)
            {
                // Stop the workers, or start them again after a stretch of changes made while they were down.
                if (_workers is not null)
                {
                    await StopWorkersAsync();
                    restartWorkersAtChange = changes + _random.Next(3, 30);
                }
            }

            if (_workers is null && changes >= restartWorkersAtChange)
            {
                await StartWorkersAsync();
            }

            if (_random.Next(150) == 0)
            {
                await RestartApiAsync();
            }

            var pick = _random.Next(100);
            var (eventId, typeId, _) = events[_random.Next(events.Count)];
            if (pick < 25 || (awaiting.Count == 0 && refundable.Count == 0 && tickets.Count == 0 && pick < 94))
            {
                var attendee = (attendeeNumber++ % 20) + 1;
                var body = PlaceBody(eventId, (typeId, _random.Next(1, 4)));
                var response = await Attendee(attendee).SendAsync(Post("/api/v1/me/orders", body));
                var data = await DataAsync(response, HttpStatusCode.Created);
                var orderId = data["id"]!.GetValue<Guid>();
                Expect(DomainEventTypes.TicketPurchased, orderId);
                awaiting.Add((orderId, attendee));
                changes++;
            }
            else if (pick < 45 && awaiting.Count > 0)
            {
                var (orderId, attendee) = Take(awaiting);
                await DataAsync(await Attendee(attendee).SendAsync(Post($"/api/v1/me/orders/{orderId}/pay", new { paymentToken = SuccessToken })), HttpStatusCode.OK);
                Expect(DomainEventTypes.OrderPaid, orderId);
                changes++;
                var issued = await TicketsAsync(cs, orderId);
                if (_random.Next(2) == 0)
                {
                    refundable.Add(orderId);
                }
                else
                {
                    foreach (var ticket in issued)
                    {
                        tickets.Enqueue((await EventOfAsync(cs, orderId), ticket.Code, ticket.Id));
                    }
                }
            }
            else if (pick < 53 && awaiting.Count > 0)
            {
                var (orderId, attendee) = Take(awaiting);
                (await Attendee(attendee).PostAsync($"/api/v1/me/orders/{orderId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
                Expect(DomainEventTypes.OrderCancelled, orderId);
                cancelled.Add((orderId, attendee));
                changes++;
            }
            else if (pick < 63 && refundable.Count > 0)
            {
                var orderId = Take(refundable);
                await DataAsync(await Admin().SendAsync(Post($"/api/v1/orders/{orderId}/refund", null)), HttpStatusCode.OK);
                Expect(DomainEventTypes.OrderRefunded, orderId);
                changes++;
            }
            else if (pick < 78 && tickets.Count > 0)
            {
                var (ticketEvent, code, ticketId) = tickets.Dequeue();
                var response = await Door(_random.Next(10)).SendAsync(Post($"/api/v1/events/{ticketEvent}/check-ins", new { ticketCode = code, gate = "North" }));
                await DataAsync(response, HttpStatusCode.Created);
                Expect(DomainEventTypes.CheckInAdmitted, ticketId);
                changes++;
            }
            else if (pick < 88)
            {
                var index = _random.Next(events.Count);
                var (id, type, version) = events[index];
                var stored = _stored[id];
                var response = await Admin().PutAsJsonAsync($"/api/v1/events/{id}", new { title = $"Soak {index} v{++_version}", description = (string?)null, startsAt = stored.Starts, endsAt = stored.Ends, version });
                var updated = await DataAsync(response, HttpStatusCode.OK);
                events[index] = (id, type, updated["version"]!.GetValue<int>());
                Expect(DomainEventTypes.EventChanged, id);
                changes++;
            }
            else if (pick < 94)
            {
                var orderId = await InsertOrderAsync(
                    cs, TestData.OrganizerA, eventId, "attendee-1", "awaiting_payment", [new LineSpec(typeId, 1)],
                    holdExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-5), placedAt: DateTimeOffset.UtcNow.AddMinutes(-20));
                await RunExpiryAsync();
                Expect(DomainEventTypes.OrderExpired, orderId);
                changes++;
            }
            else
            {
                await FailAsync(eventId, typeId, events, cancelled);
            }
        }

        // The workers must be up to finish; every event is delivered after the last restart.
        if (_workers is null)
        {
            await StartWorkersAsync();
        }

        await _api.WaitUntilOutboxDrainedAsync(TimeSpan.FromMinutes(3));
        var recorded = await RecordedAsync(cs, [.. events.Select(e => e.Id)]);
        try
        {
            await MessagingTestHelpers.WaitUntilAsync(
                async () => await ConsumedOfAsync(cs, recorded) == recorded.Count,
                "the consumer to handle every recorded event",
                TimeSpan.FromMinutes(2));
        }
        catch (TimeoutException)
        {
            var consumedNow = await ConsumedOfAsync(cs, recorded);
            var handled = _consumer.Received.Select(e => e.MessageId).ToHashSet();
            var notHandled = recorded.Where(r => !handled.Contains(r.Id)).ToList();
            throw new InvalidOperationException(
                $"Recorded {recorded.Count}, consumed rows {consumedNow}, handled distinct {handled.Count}, never handled {notHandled.Count} "
                + $"(first types: {string.Join(", ", notHandled.Take(5).Select(r => r.Key))}); dead {await ScalarAsync<long>(cs, "SELECT count(*) FROM dead_events")}.");
        }

        stopwatch.Stop();

        var received = _consumer.Received;
        var duplicates = received.Count - received.Select(e => e.MessageId).Distinct().Count();
        var summary =
            $"SC-1201 soak: {changes} successful changes and {_failedAttempts} refused attempts in {stopwatch.Elapsed.TotalSeconds:F0} s; "
            + $"{recorded.Count} events recorded; worker stops {_workerStops}, worker starts {_workerStarts}, API restarts {_apiRestarts}; "
            + $"{recorded.Count(r => received.Any(e => e.MessageId == r.Id))} of those events reached the consumer (all {received.Select(e => e.MessageId).Distinct().Count()} distinct deliveries include the seeder's sample events), {duplicates} redelivered calls (effect once); "
            + $"dead events {await ScalarAsync<long>(cs, "SELECT count(*) FROM dead_events")}.";
        TestContext.Current.TestOutputHelper?.WriteLine(summary);
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "soak-last-run.txt"), summary, TestContext.Current.CancellationToken);

        var actual = new Dictionary<string, int>();
        foreach (var key in recorded.Select(r => r.Key))
        {
            actual[key] = actual.GetValueOrDefault(key) + 1;
        }

        var missing = _expected.Where(e => actual.GetValueOrDefault(e.Key) < e.Value).Select(e => e.Key).ToList();
        var surplus = actual.Where(a => a.Value > _expected.GetValueOrDefault(a.Key)).Select(a => a.Key).ToList();
        missing.ShouldBeEmpty("a successful change has no recorded event");
        surplus.ShouldBeEmpty("an event is recorded twice or for no successful change");
        recorded.Count.ShouldBe(_expected.Values.Sum());
        recorded.Count.ShouldBe(changes, "one event per successful change (a purchase and its payment are two changes)");
        var reached = received.Select(e => e.MessageId).ToHashSet();
        recorded.Where(r => !reached.Contains(r.Id)).ShouldBeEmpty("an event never reached the consumer");
        (await ConsumedOfAsync(cs, recorded)).ShouldBe(recorded.Count);
        (await ScalarAsync<long>(cs, "SELECT count(*) FROM dead_events")).ShouldBe(0);
    }

    private async Task<long> ConsumedOfAsync(string connectionString, List<(Guid Id, string Key)> recorded)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM consumed_messages WHERE consumer = @consumer AND message_id = ANY(@ids)", connection);
        command.Parameters.AddWithValue("consumer", _consumer.Name);
        command.Parameters.AddWithValue("ids", recorded.Select(r => r.Id).ToArray());
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static T Take<T>(List<T> list)
    {
        var item = list[0];
        list.RemoveAt(0);
        return item;
    }

    private async Task RunExpiryAsync()
    {
        await using var scope = _api.Services.CreateAsyncScope();
        const string holder = "soak";
        (await scope.ServiceProvider.GetRequiredService<IJobLeaseStore>().TryAcquireAsync(JobsOptions.OrderExpiryName, holder, CancellationToken.None))
            .ShouldBeOfType<LeaseAcquisition.Acquired>();
        var run = new JobRun(Guid.CreateVersion7(), Guid.CreateVersion7().ToString("N"), JobsOptions.OrderExpiryName, holder, DateTimeOffset.UtcNow, 200, TimeSpan.FromSeconds(5));
        (await scope.ServiceProvider.GetRequiredService<ExpireOrdersJob>().RunAsync(run, CancellationToken.None)).Changed.ShouldBe(1);
    }

    /// <summary>One refused change of a random kind: it must answer with an error and record nothing.</summary>
    private async Task FailAsync(Guid eventId, Guid typeId, List<(Guid Id, Guid TypeId, int Version)> events, List<(Guid OrderId, int Attendee)> cancelled)
    {
        switch (_random.Next(4))
        {
            case 0:
                (await Attendee(1).SendAsync(Post("/api/v1/me/orders", PlaceBody(eventId, (typeId, 5_000_000))))).IsSuccessStatusCode.ShouldBeFalse();
                break;
            case 1:
                var (id, _, version) = events[0];
                (await Admin().PutAsJsonAsync($"/api/v1/events/{id}", new { title = "Stale", description = (string?)null, startsAt = DateTimeOffset.UtcNow.AddDays(1), endsAt = DateTimeOffset.UtcNow.AddDays(2), version = version + 50 })).IsSuccessStatusCode.ShouldBeFalse();
                break;
            case 2:
                (await Door(1).SendAsync(Post($"/api/v1/events/{eventId}/check-ins", new { ticketCode = "NOT-A-TICKET-CODE" }))).IsSuccessStatusCode.ShouldBeFalse();
                break;
            default:
                if (cancelled.Count > 0)
                {
                    var (orderId, attendee) = cancelled[_random.Next(cancelled.Count)];
                    (await Attendee(attendee).SendAsync(Post($"/api/v1/me/orders/{orderId}/pay", new { paymentToken = SuccessToken }))).IsSuccessStatusCode.ShouldBeFalse();
                }
                else
                {
                    (await Door(2).SendAsync(Post($"/api/v1/events/{eventId}/check-ins", new { ticketCode = "ANOTHER-WRONG-CODE" }))).IsSuccessStatusCode.ShouldBeFalse();
                }

                break;
        }

        _failedAttempts++;
    }

    private static async Task<IReadOnlyList<(Guid Id, string Code)>> TicketsAsync(string connectionString, Guid orderId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT id, code FROM tickets WHERE order_id = @order ORDER BY id", connection);
        command.Parameters.AddWithValue("order", orderId);
        var tickets = new List<(Guid, string)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tickets.Add((reader.GetGuid(0), reader.GetString(1)));
        }

        return tickets;
    }

    private static Task<Guid> EventOfAsync(string connectionString, Guid orderId) =>
        ScalarAsync<Guid>(connectionString, "SELECT event_id FROM orders WHERE id = @id", orderId);

    /// <summary>Every outbox row with the key (type and subject) the test expects for it.</summary>
    private static async Task<List<(Guid Id, string Key)>> RecordedAsync(string connectionString, HashSet<Guid> ownEvents)
    {
        var rows = await MessagingTestHelpers.OutboxAsync(connectionString);
        // The development seeder records its own sample events at every host start; they are not changes of this test.
        return [.. rows.Where(r => ownEvents.Contains(JsonNode.Parse(r.Payload)!["eventId"]!.GetValue<Guid>())).Select(r =>
        {
            var data = JsonNode.Parse(r.Payload)!;
            var subject = r.Type switch
            {
                DomainEventTypes.CheckInAdmitted => data["ticketId"]!.GetValue<Guid>(),
                DomainEventTypes.EventChanged => data["eventId"]!.GetValue<Guid>(),
                _ => data["orderId"]!.GetValue<Guid>(),
            };
            return (r.Id, $"{r.Type}:{subject}");
        })];
    }
}
