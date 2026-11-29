using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Respawn;
using Respawn.Graph;
using Serilog.Core;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// The API under test, in environment <c>Testing</c> by default, against the shared PostgreSQL container.
/// Tests that need other settings or another environment create their own instance with the options.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    public const string TestRemoteIpHeader = "X-Test-Remote-IP";

    public static readonly Guid DefaultTenantId = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");

    private readonly ApiFactoryOptions _options;
    private Respawner? _respawner;

    public ApiFactory()
        : this(new ApiFactoryOptions())
    {
    }

    internal ApiFactory(ApiFactoryOptions options)
    {
        _options = options;
        ConnectionString = options.ConnectionString ?? PostgresFixture.Current.ConnectionString;

        // HTTPS base address: the app redirects plain HTTP outside Development (API-13).
        ClientOptions.BaseAddress = new Uri("https://localhost");
        ClientOptions.AllowAutoRedirect = false;
    }

    public string ConnectionString { get; }

    public InMemoryLogSink Logs { get; } = new();

    public string EnvironmentName => _options.Environment;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_options.Environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = ConnectionString,
                ["Database:ApplyMigrationsOnStartup"] = "false",
            };
            foreach (var (key, value) in _options.Settings)
            {
                settings[key] = value;
            }

            configuration.AddInMemoryCollection(settings);
        });
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<ILogEventSink>(Logs);
            services.AddControllers().AddApplicationPart(typeof(TestOnlyController).Assembly);
            services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, TestRemoteIpStartupFilter>();
            _options.ConfigureServices?.Invoke(services);
        });
    }

    /// <summary>Deletes every row (keeping the migration history) so each test starts from an empty database.</summary>
    public async Task ResetDatabaseAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        _respawner ??= await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            SchemasToInclude = ["public"],
            TablesToIgnore = [new Table("__EFMigrationsHistory")],
        });
        await _respawner.ResetAsync(connection);
    }

    /// <summary>Lets a test choose the caller's IP address, which the in-memory server leaves empty.</summary>
    private sealed class TestRemoteIpStartupFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[TestRemoteIpHeader], out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

public sealed record ApiFactoryOptions
{
    public string Environment { get; init; } = "Testing";

    public string? ConnectionString { get; init; }

    public IReadOnlyDictionary<string, string?> Settings { get; init; } = new Dictionary<string, string?>();

    public Action<IServiceCollection>? ConfigureServices { get; init; }
}
