using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;

namespace Acme.Ticketing.IntegrationTests.Health;

/// <summary>
/// US1-3, SC-007 and the spec edge case "database becomes unavailable". Uses its own PostgreSQL container
/// on a fixed host port, so stopping it leaves the shared container alone and the connection string stays
/// valid across stop and start.
/// </summary>
public sealed class DatabaseOutageTests : IAsyncLifetime
{
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(10);

    private readonly int _hostPort = FreeTcpPort();
    private PostgreSqlContainer _container = null!;
    private ApiFactory _factory = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _container = new PostgreSqlBuilder(PostgresFixture.Image).WithPortBinding(_hostPort, 5432).Build();
        await _container.StartAsync();
        var connectionString = _container.GetConnectionString() + ";Timeout=5;Command Timeout=5";
        await PostgresFixture.MigrateAsync(connectionString);

        _factory = new ApiFactory(new ApiFactoryOptions { ConnectionString = connectionString });
        _client = _factory.CreateClient(TestTokens.DefaultAdmin());
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task Readiness_follows_the_database_down_and_back_up_without_a_restart()
    {
        (await _client.GetAsync("/health/ready")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await _container.StopAsync();

        var stopwatch = Stopwatch.StartNew();
        await WaitForStatusAsync("/health/ready", HttpStatusCode.ServiceUnavailable);
        stopwatch.Elapsed.ShouldBeLessThan(Target);
        (await _client.GetAsync("/health/live")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var failure = await _client.GetAsync("/api/test/db");
        failure.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        failure.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var raw = await failure.Content.ReadAsStringAsync();
        var problem = JsonNode.Parse(raw)!;
        problem["title"]!.GetValue<string>().ShouldBe(GlobalExceptionHandler.UnexpectedErrorTitle);
        problem["traceId"].ShouldNotBeNull();
        problem["correlationId"].ShouldNotBeNull();
        foreach (var leak in new[] { "Npgsql", "SELECT", "Host=", "Password", "Exception", _hostPort.ToString() })
        {
            raw.ShouldNotContain(leak, Case.Insensitive);
        }

        await _container.StartAsync();

        stopwatch.Restart();
        await WaitForStatusAsync("/health/ready", HttpStatusCode.OK);
        await WaitForStatusAsync("/api/test/db", HttpStatusCode.OK);
        stopwatch.Elapsed.ShouldBeLessThan(Target);
    }

    private async Task WaitForStatusAsync(string path, HttpStatusCode expected)
    {
        var deadline = Stopwatch.StartNew();
        HttpStatusCode last;
        do
        {
            last = (await _client.GetAsync(path)).StatusCode;
            if (last == expected)
            {
                return;
            }

            await Task.Delay(250);
        }
        while (deadline.Elapsed < Target);

        last.ShouldBe(expected, $"{path} did not reach {expected} within {Target.TotalSeconds} s");
    }

    private static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
