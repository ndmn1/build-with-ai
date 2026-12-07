using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;
using Acme.Ticketing.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Operations;

/// <summary>
/// The operations tool (feature 012 T040, contracts/operations-cli.md) through its command classes against the test database: list filters,
/// show, replay, remove, outbox stats, exit codes 0 to 3, JSON, no host or worker, one log line per write and no personal data in any output.
/// </summary>
public sealed class OperationsToolTests : IAsyncLifetime
{
    private static readonly Guid OrganizerB = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    private ApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new ApiFactory(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off });
        _factory.CreateClient().Dispose();
        await _factory.ResetDatabaseAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private sealed record Result(int Exit, string Out, string Err, IReadOnlyList<string> Logs)
    {
        public string[] Lines => Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private sealed class CaptureProvider : ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => categoryName == "ticketing-ops" ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines)
            {
                Lines.Add(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }

    private Task<Result> RunAsync(string line, string? input = null, string? connectionString = null, bool noDatabaseSetting = false)
    {
        var settings = new Dictionary<string, string?>();
        if (!noDatabaseSetting)
        {
            settings["Database:ConnectionString"] = connectionString ?? _factory.ConnectionString;
        }

        return RunAsync(line, settings, input);
    }

    private static async Task<Result> RunAsync(string line, Dictionary<string, string?> settings, string? input)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var capture = new CaptureProvider();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var app = new OperationsApp(
            () => OperationsServices.Build(configuration, logging => logging.AddProvider(capture)),
            new StringReader(input ?? string.Empty),
            output,
            error,
            "operator-1");
        var exit = await app.RunAsync(line.Split(' ', StringSplitOptions.RemoveEmptyEntries), TestContext.Current.CancellationToken);
        return new Result(exit, output.ToString(), error.ToString(), [.. capture.Lines]);
    }

    private async Task<Guid> DeadAsync(
        Guid? tenantId = null,
        string consumer = "recording",
        string type = "order.paid",
        TimeSpan? age = null,
        bool pending = false,
        bool replayed = false,
        string reason = "boom",
        string? payload = null)
    {
        var tenant = tenantId ?? TestData.OrganizerA;
        var messageId = await OutboxRows.InsertAsync(_factory.ConnectionString, tenant, type, DateTimeOffset.UtcNow, payload);
        var id = Guid.CreateVersion7();
        await using var db = PostgresFixture.CreateDbContext(_factory.ConnectionString, Guid.Empty);
        db.DeadEvents.Add(new DeadEventRow
        {
            Id = id,
            TenantId = tenant,
            Consumer = consumer,
            MessageId = messageId,
            Type = type,
            Reason = reason,
            Attempts = 5,
            DeadAt = DateTimeOffset.UtcNow - (age ?? TimeSpan.FromMinutes(1)),
            ReplayRequestedAt = pending || replayed ? DateTimeOffset.UtcNow : null,
            ReplayedAt = replayed ? DateTimeOffset.UtcNow : null,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    private Task<long> CountAsync(string sql) => ScalarAsync<long>(_factory.ConnectionString, sql);

    [Fact]
    public async Task List_prints_newest_first_with_the_columns_of_the_contract_and_the_organizer_on_every_row()
    {
        var older = await DeadAsync(age: TimeSpan.FromHours(2));
        var newer = await DeadAsync(OrganizerB, "other", "ticket.purchased", TimeSpan.FromMinutes(5));

        var result = await RunAsync("events dead list");

        result.Exit.ShouldBe(0);
        result.Lines.Length.ShouldBe(2);
        var first = result.Lines[0].Split('\t');
        first.Length.ShouldBe(9);
        first[0].ShouldBe(newer.ToString());
        first[1].ShouldBe(OrganizerB.ToString());
        first[2].ShouldBe("other");
        first[3].ShouldBe("ticket.purchased");
        first[5].ShouldBe("5");
        first[8].ShouldBe("none");
        result.Lines[1].ShouldStartWith(older.ToString());
    }

    [Fact]
    public async Task List_filters_by_tenant_consumer_and_type_and_a_tenant_filter_reads_only_that_tenant()
    {
        await DeadAsync(TestData.OrganizerA, "recording", "order.paid");
        await DeadAsync(OrganizerB, "recording", "order.paid");
        await DeadAsync(OrganizerB, "notifications", "event.changed");

        (await RunAsync($"events dead list --tenant {OrganizerB}")).Lines.ShouldAllBe(l => l.Contains(OrganizerB.ToString(), StringComparison.Ordinal));
        (await RunAsync($"events dead list --tenant {OrganizerB}")).Lines.Length.ShouldBe(2);
        (await RunAsync("events dead list --consumer notifications")).Lines.Length.ShouldBe(1);
        (await RunAsync("events dead list --type order.paid")).Lines.Length.ShouldBe(2);
        (await RunAsync($"events dead list --tenant {OrganizerB} --consumer recording --type order.paid")).Lines.Length.ShouldBe(1);
    }

    [Fact]
    public async Task List_defaults_to_fifty_rows_and_refuses_a_limit_outside_one_to_a_thousand()
    {
        await using (var db = PostgresFixture.CreateDbContext(_factory.ConnectionString, Guid.Empty))
        {
            for (var i = 0; i < 60; i++)
            {
                db.DeadEvents.Add(new DeadEventRow
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = TestData.OrganizerA,
                    Consumer = "c",
                    MessageId = Guid.CreateVersion7(),
                    Type = "t",
                    Reason = "r",
                    Attempts = 5,
                    DeadAt = DateTimeOffset.UtcNow.AddSeconds(-i),
                });
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        (await RunAsync("events dead list")).Lines.Length.ShouldBe(50);
        (await RunAsync("events dead list --limit 7")).Lines.Length.ShouldBe(7);
        (await RunAsync("events dead list --limit 1000")).Lines.Length.ShouldBe(60);
        (await RunAsync("events dead list --limit 1001")).Exit.ShouldBe(1);
        (await RunAsync("events dead list --limit 0")).Exit.ShouldBe(1);
        (await RunAsync("events dead list --limit abc")).Exit.ShouldBe(1);
    }

    [Fact]
    public async Task Json_prints_the_same_rows_as_a_json_array()
    {
        var id = await DeadAsync(pending: true);

        var result = await RunAsync("events dead list --json");

        result.Exit.ShouldBe(0);
        var rows = JsonNode.Parse(result.Out)!.AsArray();
        rows.Count.ShouldBe(1);
        rows[0]!["id"]!.GetValue<Guid>().ShouldBe(id);
        rows[0]!["tenantId"]!.GetValue<Guid>().ShouldBe(TestData.OrganizerA);
        rows[0]!["replayState"]!.GetValue<string>().ShouldBe("pending");
    }

    [Fact]
    public async Task Show_prints_the_row_and_the_payload_and_an_unknown_id_exits_three()
    {
        var orderId = Guid.NewGuid();
        var id = await DeadAsync(payload: $$"""{"orderId":"{{orderId}}","eventId":"{{Guid.NewGuid()}}","ticketTypes":[]}""");

        var text = await RunAsync($"events dead show {id}");
        text.Exit.ShouldBe(0);
        text.Lines.Length.ShouldBe(2);
        text.Lines[1].ShouldStartWith("payload\t");
        text.Lines[1].ShouldContain(orderId.ToString());

        var json = await RunAsync($"events dead show {id} --json");
        JsonNode.Parse(json.Out)!["payload"]!["orderId"]!.GetValue<Guid>().ShouldBe(orderId);

        (await RunAsync($"events dead show {Guid.NewGuid()}")).Exit.ShouldBe(3);
        (await RunAsync("events dead show not-a-guid")).Exit.ShouldBe(1);
        (await RunAsync("events dead show")).Exit.ShouldBe(1);
    }

    [Fact]
    public async Task Replay_marks_one_row_and_a_replayed_or_unknown_row_exits_three()
    {
        var id = await DeadAsync();
        var done = await DeadAsync(replayed: true);

        (await RunAsync($"events dead replay {id}")).Exit.ShouldBe(0);

        (await CountAsync($"SELECT count(*) FROM dead_events WHERE id = '{id}' AND replay_requested_at IS NOT NULL AND replayed_at IS NULL")).ShouldBe(1);
        (await RunAsync($"events dead replay {done}")).Exit.ShouldBe(3);
        (await RunAsync($"events dead replay {Guid.NewGuid()}")).Exit.ShouldBe(3);
    }

    [Fact]
    public async Task Replay_all_with_a_filter_asks_for_confirmation_unless_yes_is_given()
    {
        await DeadAsync(TestData.OrganizerA);
        await DeadAsync(OrganizerB);
        await DeadAsync(OrganizerB);
        const string pendingB = "SELECT count(*) FROM dead_events WHERE replay_requested_at IS NOT NULL";

        var declined = await RunAsync($"events dead replay --all --tenant {OrganizerB}", input: "n\n");
        declined.Exit.ShouldBe(1);
        (await CountAsync(pendingB)).ShouldBe(0);

        var confirmed = await RunAsync($"events dead replay --all --tenant {OrganizerB}", input: "y\n");
        confirmed.Exit.ShouldBe(0);
        confirmed.Lines.ShouldBe(["replay requested\t2"]);
        (await CountAsync(pendingB)).ShouldBe(2);

        var yes = await RunAsync("events dead replay --all --consumer recording --yes");
        yes.Exit.ShouldBe(0);
        (await CountAsync(pendingB)).ShouldBe(3);
        (await RunAsync("events dead replay --all --tenant " + Guid.NewGuid() + " --yes")).Exit.ShouldBe(3);
    }

    [Fact]
    public async Task Replay_all_refuses_more_than_a_hundred_rows_without_a_tenant_or_consumer_filter()
    {
        await using (var db = PostgresFixture.CreateDbContext(_factory.ConnectionString, Guid.Empty))
        {
            for (var i = 0; i < 101; i++)
            {
                db.DeadEvents.Add(new DeadEventRow
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = TestData.OrganizerA,
                    Consumer = "c",
                    MessageId = Guid.CreateVersion7(),
                    Type = "t",
                    Reason = "r",
                    Attempts = 5,
                    DeadAt = DateTimeOffset.UtcNow,
                });
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var refused = await RunAsync("events dead replay --all --yes");

        refused.Exit.ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM dead_events WHERE replay_requested_at IS NOT NULL")).ShouldBe(0);
        (await RunAsync("events dead replay --all --consumer c --yes")).Exit.ShouldBe(0);
        (await CountAsync("SELECT count(*) FROM dead_events WHERE replay_requested_at IS NOT NULL")).ShouldBe(101);
    }

    [Fact]
    public async Task Remove_deletes_a_row_and_refuses_one_with_a_pending_replay()
    {
        var plain = await DeadAsync();
        var pending = await DeadAsync(pending: true);

        (await RunAsync($"events dead remove {plain}")).Exit.ShouldBe(0);
        (await RunAsync($"events dead remove {pending}")).Exit.ShouldBe(1);
        (await RunAsync($"events dead remove {Guid.NewGuid()}")).Exit.ShouldBe(3);

        (await CountAsync("SELECT count(*) FROM dead_events")).ShouldBe(1);
        (await CountAsync($"SELECT count(*) FROM dead_events WHERE id = '{pending}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Remove_older_than_deletes_old_rows_and_keeps_new_ones_and_pending_replays()
    {
        await DeadAsync(age: TimeSpan.FromDays(40));
        await DeadAsync(age: TimeSpan.FromDays(40), replayed: true);
        var pending = await DeadAsync(age: TimeSpan.FromDays(40), pending: true);
        var recent = await DeadAsync(age: TimeSpan.FromDays(2));

        var result = await RunAsync("events dead remove --older-than 30");

        result.Exit.ShouldBe(0);
        result.Out.ShouldContain("removed\t2");
        (await CountAsync("SELECT count(*) FROM dead_events")).ShouldBe(2);
        (await CountAsync($"SELECT count(*) FROM dead_events WHERE id IN ('{pending}', '{recent}')")).ShouldBe(2);

        // Only the pending row is old now: refused, nothing removed.
        (await RunAsync("events dead remove --older-than 30")).Exit.ShouldBe(1);
        (await RunAsync("events dead remove --older-than 0")).Exit.ShouldBe(1);
        (await RunAsync("events dead remove --older-than 3651")).Exit.ShouldBe(1);
        (await RunAsync("events dead remove --older-than 1000")).Exit.ShouldBe(3);
    }

    [Fact]
    public async Task Outbox_stats_prints_unpublished_oldest_age_and_published_counts()
    {
        await OutboxRows.InsertManyAsync(_factory.ConnectionString, TestData.OrganizerA, 3);
        await OutboxRows.InsertManyAsync(_factory.ConnectionString, OrganizerB, 2, publishedAt: DateTimeOffset.UtcNow);

        var text = await RunAsync("events outbox stats");
        text.Exit.ShouldBe(0);
        var cells = text.Lines.ShouldHaveSingleItem().Split('\t');
        cells[1].ShouldBe("3");
        cells[5].ShouldBe("2");

        var json = JsonNode.Parse((await RunAsync("events outbox stats --json")).Out)!;
        json["unpublished"]!.GetValue<int>().ShouldBe(3);
        json["publishedInRetention"]!.GetValue<int>().ShouldBe(2);
        json["oldestAgeSeconds"]!.GetValue<long>().ShouldBeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task Exit_codes_one_for_usage_errors_two_for_an_unreachable_database()
    {
        (await RunAsync("events dead frobnicate")).Exit.ShouldBe(1);
        (await RunAsync("events dead list --nonsense 1")).Exit.ShouldBe(1);
        (await RunAsync("events dead list --tenant nope")).Exit.ShouldBe(1);
        (await RunAsync(string.Empty)).Exit.ShouldBe(1);
        (await RunAsync("--help")).Exit.ShouldBe(0);

        var unreachable = await RunAsync("events dead list", connectionString: "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=never-shown;Timeout=3;Pooling=false");
        unreachable.Exit.ShouldBe(2);
        (unreachable.Out + unreachable.Err).ShouldNotContain("never-shown");

        var missing = await RunAsync("events dead list", noDatabaseSetting: true);
        missing.Exit.ShouldBe(1);
        missing.Err.ShouldContain("Database:ConnectionString");
    }

    [Fact]
    public async Task No_host_or_worker_is_started_and_no_broker_smtp_or_redis_setting_is_needed()
    {
        await DeadAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Database:ConnectionString"] = _factory.ConnectionString }).Build();
        await using (var provider = OperationsServices.Build(configuration))
        {
            provider.GetServices<IHostedService>().ShouldBeEmpty();
            provider.GetService<IHostApplicationLifetime>().ShouldBeNull();
        }

        var result = await RunAsync("events dead list");

        result.Exit.ShouldBe(0);
        (await CountAsync("SELECT count(*) FROM job_leases")).ShouldBe(0);
        (await CountAsync("SELECT count(*) FROM outbox_messages WHERE published_at IS NOT NULL AND published_at > now() - interval '1 minute' AND claimed_by IS NOT NULL")).ShouldBe(0);
    }

    [Fact]
    public async Task Each_write_logs_one_line_with_the_operator_and_the_command_and_no_payload_and_a_read_logs_none()
    {
        var orderId = Guid.NewGuid();
        var id = await DeadAsync(payload: $$"""{"orderId":"{{orderId}}","eventId":"{{Guid.NewGuid()}}","ticketTypes":[]}""");

        (await RunAsync("events dead list")).Logs.ShouldBeEmpty();
        (await RunAsync($"events dead show {id}")).Logs.ShouldBeEmpty();

        var replay = await RunAsync($"events dead replay {id}");
        var line = replay.Logs.ShouldHaveSingleItem();
        line.ShouldContain("operator-1");
        line.ShouldContain("events dead replay");
        line.ShouldNotContain(orderId.ToString());

        var all = await RunAsync("events dead replay --all --consumer recording --yes");
        all.Logs.ShouldHaveSingleItem().ShouldContain("events dead replay --all");
    }

    [Fact]
    public async Task No_output_line_contains_a_name_an_email_a_phone_or_a_ticket_code()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDeadEventStore>().AddAsync(
                new DeadEvent(
                    Guid.CreateVersion7(), TestData.OrganizerA, "notifications", Guid.CreateVersion7(), "order.paid",
                    "failed for jane.doe@example.com or +31 6 12345678", 5, DateTimeOffset.UtcNow, null, null),
                TestContext.Current.CancellationToken);
        }

        var id = await DeadAsync(payload: $$"""{"orderId":"{{Guid.NewGuid()}}","eventId":"{{Guid.NewGuid()}}","ticketTypes":[{"ticketTypeId":"{{Guid.NewGuid()}}","quantity":2}]}""");
        var outputs = new[]
        {
            await RunAsync("events dead list"),
            await RunAsync("events dead list --json"),
            await RunAsync($"events dead show {id}"),
            await RunAsync($"events dead show {id} --json"),
            await RunAsync("events outbox stats"),
        };

        foreach (var text in outputs.Select(o => o.Out + o.Err))
        {
            text.ShouldNotContain("jane.doe@example.com");
            text.ShouldNotContain("12345678");
            text.ShouldNotContain("Jane", Case.Insensitive);
        }
    }

    [Fact]
    public void The_parser_reads_words_options_flags_and_equals_forms()
    {
        var parsed = ParsedArgs.Parse(["events", "dead", "list", "--limit=7", "--tenant", "abc", "--json"]);

        parsed.Words.ShouldBe(["events", "dead", "list"]);
        parsed.Option("limit").ShouldBe("7");
        parsed.Option("tenant").ShouldBe("abc");
        parsed.Flag("json").ShouldBeTrue();
        parsed.Flag("yes").ShouldBeFalse();
        Should.Throw<UsageException>(() => ParsedArgs.Parse(["list", "--limit"]));
    }
}
