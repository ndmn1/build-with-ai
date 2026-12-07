using System.Net.Http.Json;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Infrastructure.Options;
using Acme.Ticketing.Infrastructure.Persistence;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>One PostgreSQL 18 container and one Redis container per test run; the database is migrated once on start.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Image = "postgres:18";

    public const string RedisImage = "redis:8";

    public const string RabbitMqImage = "rabbitmq:4.4-management";

    public const string MailpitImage = "axllent/mailpit:v1.34";

    private const int MailpitSmtpContainerPort = 1025;

    private const int MailpitHttpContainerPort = 8025;

    // The purchase concurrency tests run 200 requests at once, each on its own connection; the default limit of 100 would
    // make them depend on how many idle pooled connections earlier tests left behind.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image).WithCommand("-c", "max_connections=400").Build();

    private readonly RedisContainer _redis = new RedisBuilder(RedisImage).WithLogger(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Build();

    // RabbitMQ and Mailpit start only when the messaging mode or a test needs them (feature 012 T024).
    private readonly SemaphoreSlim _optionalContainers = new(1, 1);
    private RabbitMqContainer? _rabbitMq;
    private IContainer? _mailpit;
    private TcpFaultProxy? _unreachableBroker;
    private TcpFaultProxy? _unreachableSmtp;
    private TcpFaultProxy? _unreachableBackplane;

    /// <summary>Set once the container is ready, for class fixtures that the runner creates without arguments.</summary>
    public static PostgresFixture Current { get; private set; } = null!;

    public string ConnectionString => _container.GetConnectionString();

    /// <summary>The shared Redis container's address, <c>host:port</c> (no password). Used by the cache modes and the fault proxy (feature 011).</summary>
    public string RedisConnectionString => _redis.GetConnectionString();

    /// <summary>The shared RabbitMQ container's AMQP URI. Starts it on first use.</summary>
    public string RabbitMqConnectionString => EnsureRabbitMqAsync().GetAwaiter().GetResult();

    /// <summary>The host port of Mailpit's SMTP listener. Starts the container on first use.</summary>
    public int MailpitSmtpPort => Mailpit().GetMappedPublicPort(MailpitSmtpContainerPort);

    /// <summary>The base address of Mailpit's HTTP API. Starts the container on first use.</summary>
    public string MailpitApiUrl => $"http://127.0.0.1:{Mailpit().GetMappedPublicPort(MailpitHttpContainerPort)}";

    /// <summary>Cut proxies the <c>unreachable</c> mode points the broker, SMTP and backplane settings at: nothing listens, so connections are refused.</summary>
    public TcpFaultProxy UnreachableBrokerProxy => _unreachableBroker ??= NewCutProxy();

    public TcpFaultProxy UnreachableSmtpProxy => _unreachableSmtp ??= NewCutProxy();

    public TcpFaultProxy UnreachableBackplaneProxy => _unreachableBackplane ??= NewCutProxy();

    public async ValueTask InitializeAsync()
    {
        var mode = MessagingTestMode.Value;
        var starts = new List<Task> { _container.StartAsync(), _redis.StartAsync() };
        if (MessagingTestMode.NeedsRabbitMq(mode))
        {
            starts.Add(EnsureRabbitMqAsync());
        }

        if (MessagingTestMode.NeedsMailpit(mode))
        {
            starts.Add(EnsureMailpitAsync());
        }

        await Task.WhenAll(starts);
        await MigrateAsync(ConnectionString);
        Current = this;
    }

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync();
        await _redis.DisposeAsync();
        if (_rabbitMq is not null)
        {
            await _rabbitMq.DisposeAsync();
        }

        if (_mailpit is not null)
        {
            await _mailpit.DisposeAsync();
        }

        foreach (var proxy in new[] { _unreachableBroker, _unreachableSmtp, _unreachableBackplane })
        {
            if (proxy is not null)
            {
                await proxy.DisposeAsync();
            }
        }

        _optionalContainers.Dispose();
    }

    /// <summary>Starts the shared RabbitMQ container if it is not running and returns its AMQP URI (credentials included, test container only).</summary>
    public async Task<string> EnsureRabbitMqAsync()
    {
        await _optionalContainers.WaitAsync();
        try
        {
            if (_rabbitMq is null)
            {
                var container = new RabbitMqBuilder(RabbitMqImage).WithPortBinding(15672, true).WithLogger(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Build();
                await container.StartAsync();
                _rabbitMq = container;
            }

            return _rabbitMq.GetConnectionString();
        }
        finally
        {
            _optionalContainers.Release();
        }
    }

    /// <summary>
    /// Empties every queue of the shared RabbitMQ (through its management API), because a message of the previous test, a delayed retry
    /// for one, must never reach a host of the next test: tests reuse tenant ids, and the broker outlives every test host.
    /// </summary>
    public async Task PurgeRabbitMqAsync()
    {
        if (_rabbitMq is null)
        {
            return;
        }

        using var http = new HttpClient { BaseAddress = new Uri($"http://{_rabbitMq.Hostname}:{_rabbitMq.GetMappedPublicPort(15672)}/") };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($"{RabbitMqBuilder.DefaultUsername}:{RabbitMqBuilder.DefaultPassword}")));
        var queues = await http.GetFromJsonAsync<System.Text.Json.Nodes.JsonArray>("api/queues/%2F?columns=name");
        foreach (var name in (queues ?? []).Select(q => q?["name"]?.GetValue<string>()).Where(n => n is not null && n.StartsWith("acme.q.", StringComparison.Ordinal)))
        {
            using var response = await http.DeleteAsync($"api/queues/%2F/{Uri.EscapeDataString(name!)}/contents");
            response.EnsureSuccessStatusCode();
        }
    }

    /// <summary>Starts the shared Mailpit container (SMTP on 1025, HTTP API on 8025) if it is not running.</summary>
    public async Task EnsureMailpitAsync()
    {
        await _optionalContainers.WaitAsync();
        try
        {
            if (_mailpit is null)
            {
                var container = new ContainerBuilder(MailpitImage)
                    .WithPortBinding(MailpitSmtpContainerPort, true)
                    .WithPortBinding(MailpitHttpContainerPort, true)
                    .WithLogger(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)
                    .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(MailpitHttpContainerPort).ForPath("/livez")))
                    .Build();
                await container.StartAsync();
                _mailpit = container;
            }

        }
        finally
        {
            _optionalContainers.Release();
        }
    }

    /// <summary>True once Mailpit has been started by the mode or a test.</summary>
    public bool MailpitStarted => _mailpit is not null;

    private IContainer Mailpit()
    {
        EnsureMailpitAsync().GetAwaiter().GetResult();
        return _mailpit!;
    }

    private static TcpFaultProxy NewCutProxy()
    {
        var proxy = new TcpFaultProxy("127.0.0.1", CacheTestMode.FreeTcpPort());
        proxy.Cut();
        return proxy;
    }

    /// <summary>Runs <c>redis-cli</c> in the container and returns what it printed.</summary>
    public async Task<string> RedisCliAsync(params string[] arguments)
    {
        var result = await _redis.ExecAsync(["redis-cli", .. arguments]);
        return result.Stdout.Trim();
    }

    /// <summary>Empties Redis, because tests reuse IDs and a kept answer of one test must never be seen by the next (research R110).</summary>
    public async Task FlushRedisAsync()
    {
        var result = await _redis.ExecAsync(["redis-cli", "FLUSHALL"]);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException("Flushing the test Redis failed: " + result.Stderr);
        }
    }

    public static async Task MigrateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using var db = CreateDbContext(connectionString, Guid.Empty);
        await db.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>A context outside the app, for arranging and inspecting rows directly.</summary>
    public static TicketingDbContext CreateDbContext(string connectionString, Guid tenantId)
    {
        var builder = new DbContextOptionsBuilder<TicketingDbContext>();
        builder.UseConfiguredProvider(new DatabaseOptions { ConnectionString = connectionString });
        return new TicketingDbContext(builder.Options, new FixedTenant(tenantId));
    }

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;

        public bool HasTenant => tenantId != Guid.Empty;
    }
}
