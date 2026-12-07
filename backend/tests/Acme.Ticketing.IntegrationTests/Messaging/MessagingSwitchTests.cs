using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.IntegrationTests.Messaging;

/// <summary>
/// FR-1230 to FR-1232 and FR-1237 for events: off means no worker, no outbox table access on the request path, no readiness entry and no counters;
/// on with the broker unreachable still serves every request as before; workers off runs neither relay nor consumers and says so once; wrong
/// settings stop the start naming the key and never the value.
/// </summary>
public sealed class MessagingSwitchTests : IAsyncLifetime
{
    private readonly List<ApiFactory> _factories = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    private async Task<ApiFactory> StartAsync(IReadOnlyDictionary<string, string?> settings, Action<IServiceCollection>? configure = null)
    {
        var factory = new ApiFactory(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = settings, ConfigureServices = configure });
        _factories.Add(factory);
        factory.CreateClient().Dispose();
        await factory.ResetDatabaseAsync();
        return factory;
    }

    private static async Task<HttpResponseMessage> PurchaseAsync(ApiFactory factory)
    {
        var eventId = await TestData.InsertEventAsync(factory.ConnectionString);
        var typeId = await TestData.InsertTicketTypeAsync(factory.ConnectionString, eventId);
        using var client = factory.CreateClient(TestTokens.Attendee(1, TestData.OrganizerA));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/me/orders")
        {
            Content = JsonContent.Create(new
            {
                eventId,
                buyerName = "Ada Attendee",
                buyerEmail = "ada@example.com",
                lines = new[] { new { ticketTypeId = typeId, quantity = 2 } },
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private static Action<IServiceCollection> LogCommands(CommandLog log) => services =>
        services.AddDbContext<TicketingDbContext>((_, options) => options.AddInterceptors(log));

    [Fact]
    public async Task Off_starts_no_worker_reads_and_writes_no_outbox_table_and_has_no_readiness_entry_or_counters()
    {
        var log = new CommandLog();
        var factory = await StartAsync(new Dictionary<string, string?>(), LogCommands(log));
        using var collector = new MeterCollector(factory.Services.GetRequiredService<MessagingTelemetry>().Meter);

        var response = await PurchaseAsync(factory);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        log.Commands.ShouldNotBeEmpty("the command log sees the purchase");
        log.Commands.ShouldNotContain(c => c.Contains("outbox_messages", StringComparison.OrdinalIgnoreCase));
        // The hosts are registered but do nothing: the relay ends at once and no transport was ever created.
        var relay = factory.Services.GetServices<IHostedService>().OfType<OutboxRelayService>().Single();
        (relay.ExecuteTask is not null).ShouldBeTrue();
        relay.ExecuteTask!.IsCompletedSuccessfully.ShouldBeTrue();
        factory.Logs.Events.ShouldNotContain(e => e.RenderMessage().Contains("Messaging is on", StringComparison.Ordinal));
        factory.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.ShouldNotContain(r => r.Name == "messaging");
        (await MessagingTestHelpers.OutboxAsync(factory.ConnectionString)).ShouldBeEmpty();
        foreach (var name in new[] { "messaging.events.recorded", "messaging.events.published", "messaging.events.publish_failures", "messaging.consumer.deliveries" })
        {
            collector.Has(name).ShouldBeFalse($"{name} is not counted while messaging is off");
        }

        using var health = factory.CreateClient();
        (await health.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task On_the_same_purchase_writes_the_outbox_row_and_counts_it()
    {
        var log = new CommandLog();
        var factory = await StartAsync(MessagingTestHelpers.MemorySettings(workers: false), LogCommands(log));
        using var collector = new MeterCollector(factory.Services.GetRequiredService<MessagingTelemetry>().Meter);

        (await PurchaseAsync(factory)).StatusCode.ShouldBe(HttpStatusCode.Created);

        log.Commands.ShouldContain(c => c.Contains("outbox_messages", StringComparison.OrdinalIgnoreCase));
        (await MessagingTestHelpers.OutboxAsync(factory.ConnectionString)).ShouldHaveSingleItem().Type.ShouldBe("ticket.purchased");
        collector.Value("messaging.events.recorded", "type=ticket.purchased").ShouldBe(1);
        factory.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.ShouldContain(r => r.Name == "messaging");
    }

    [Fact]
    public async Task With_the_broker_unreachable_every_request_answers_as_usual_while_rows_wait()
    {
        var control = new PublisherControl { Fail = true };
        var factory = await StartAsync(MessagingTestHelpers.MemorySettings(), services => services.UseControllablePublisher(control));

        var response = await PurchaseAsync(factory);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(control.Calls >= 1), "a publish attempt");
        (await MessagingTestHelpers.UnpublishedOutboxCountAsync(factory.ConnectionString)).ShouldBe(1);
        using var client = factory.CreateClient();
        (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task With_workers_off_no_relay_or_consumer_runs_and_one_line_says_so()
    {
        var consumer = new RecordingConsumer();
        var factory = await StartAsync(MessagingTestHelpers.MemorySettings(workers: false), services => services.Register(consumer));
        await OutboxRows.InsertAsync(factory.ConnectionString, TestData.OrganizerA);
        await Task.Delay(1200, TestContext.Current.CancellationToken);

        (await MessagingTestHelpers.UnpublishedOutboxCountAsync(factory.ConnectionString)).ShouldBe(1);
        consumer.Received.ShouldBeEmpty();
    }

    [Fact]
    public async Task With_workers_off_the_one_line_is_logged_at_start()
    {
        var factory = new ApiFactory(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = MessagingTestHelpers.MemorySettings(workers: false) });
        _factories.Add(factory);
        factory.CreateClient().Dispose();

        var lines = await factory.Logs.WaitForAsync(events => events.Any(e => e.RenderMessage().Contains("WorkersEnabled", StringComparison.Ordinal)), TimeSpan.FromSeconds(5));

        lines.Count(e => e.RenderMessage().Contains("WorkersEnabled", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public void Wrong_settings_stop_the_start_naming_the_key_and_never_its_value()
    {
        var factory = new ApiFactory(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            Settings = new Dictionary<string, string?>
            {
                ["Messaging:Enabled"] = "true",
                ["Messaging:Provider"] = "RabbitMq",
                ["Messaging:RabbitMq:ConnectionString"] = "amqp://acme:s3cr3t-pass-word@127.0.0.1:5672/",
                ["Messaging:Outbox:BatchSize"] = "0",
            },
        });
        _factories.Add(factory);

        var failure = Should.Throw<Exception>(() => factory.CreateClient());

        var text = string.Join(" | ", Chain(failure).Select(e => e.Message));
        text.ShouldContain("Messaging:Outbox:BatchSize");
        text.ShouldNotContain("s3cr3t-pass-word");
    }

    [Fact]
    public void A_missing_connection_string_for_the_broker_stops_the_start_naming_its_key()
    {
        var factory = new ApiFactory(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            Settings = new Dictionary<string, string?> { ["Messaging:Enabled"] = "true", ["Messaging:Provider"] = "RabbitMq" },
        });
        _factories.Add(factory);

        var failure = Should.Throw<Exception>(() => factory.CreateClient());

        string.Join(" | ", Chain(failure).Select(e => e.Message)).ShouldContain("Messaging:RabbitMq:ConnectionString");
    }

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }

    /// <summary>Records the text of every SQL command the context runs.</summary>
    private sealed class CommandLog : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> _commands = new();

        public IReadOnlyList<string> Commands => [.. _commands];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            _commands.Enqueue(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            _commands.Enqueue(command.CommandText);
            return base.NonQueryExecuting(command, eventData, result);
        }
    }
}
