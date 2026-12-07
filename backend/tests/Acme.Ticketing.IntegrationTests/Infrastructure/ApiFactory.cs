using System.Net;
using System.Net.Http.Headers;
using Acme.Ticketing.Infrastructure.Payments;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Npgsql;
using Respawn;
using Respawn.Graph;
using Serilog.Core;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// The API under test, in environment <c>Testing</c> by default, against the shared PostgreSQL container.
/// Tests that need other settings or another environment create their own instance with the options.
/// It trusts <see cref="TestTokens"/>: in Development and Testing through the production settings path
/// (<c>Authentication:Schemes:Bearer:SigningKeys</c>), elsewhere in code, because startup validation refuses
/// local signing keys outside Development and Testing (research R24).
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    public const string TestRemoteIpHeader = "X-Test-Remote-IP";

    public static readonly Guid DefaultTenantId = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");

    /// <summary>The placeholder identity provider of hosts outside Development and Testing. Never contacted.</summary>
    public const string PlaceholderAuthority = "https://identity.test.invalid/realms/acme";

    /// <summary>The placeholder payment provider of hosts outside Development and Testing. Never contacted.</summary>
    public const string PlaceholderPaymentsUrl = "https://payments.test.invalid/";

    private const string BearerSection = "Authentication:Schemes:Bearer";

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
        CacheEnabled = bool.TryParse(EffectiveCacheSettings(options)["Cache:Enabled"], out var enabled) && enabled;

        // HTTPS base address: the app redirects plain HTTP outside Development (API-13).
        ClientOptions.BaseAddress = new Uri("https://localhost");
        ClientOptions.AllowAutoRedirect = false;
    }

    public string ConnectionString { get; }

    /// <summary>True when this copy runs with the read cache on, by the suite's cache mode or by its own settings (feature 011).</summary>
    public bool CacheEnabled { get; }

    public InMemoryLogSink Logs { get; } = new();

    /// <summary>The messaging mode of this copy: the test's own <see cref="ApiFactoryOptions.MessagingMode"/> or the suite's <c>ACME_TEST_MESSAGING</c>.</summary>
    public string MessagingMode => MessagingTestMode.Parse(_options.MessagingMode ?? MessagingTestMode.Value);

    /// <summary>
    /// Another running copy of the service on the same database and the same providers (broker, Mailpit, Redis backplane), as a second
    /// instance in a deployment; <paramref name="settings"/> override single settings of the copy only. Dispose it like any factory.
    /// </summary>
    public ApiFactory CreateCopy(IReadOnlyDictionary<string, string?>? settings = null)
    {
        var merged = _options.Settings.ToDictionary(s => s.Key, s => s.Value);
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            merged[key] = value;
        }

        return new ApiFactory(_options with { ConnectionString = ConnectionString, Settings = merged });
    }

    public string EnvironmentName => _options.Environment;

    /// <summary>The in-memory sandbox provider the app uses in Testing: script outcomes and read recorded calls (T057).</summary>
    public SimulatedPaymentGateway Payments => Services.GetRequiredService<SimulatedPaymentGateway>();

    /// <summary>Development and Testing accept local signing keys from settings; other environments don't.</summary>
    private bool AllowsLocalKeys => _options.Environment is "Development" or "Testing";

    /// <summary>A client that sends <paramref name="token"/> as a bearer credential, or none when it is null.</summary>
    public HttpClient CreateClient(string? token)
    {
        var client = CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_options.Environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["Database:ConnectionString"] = ConnectionString,
                ["Database:ApplyMigrationsOnStartup"] = "false",
                [$"{BearerSection}:ValidAudiences:0"] = TestTokens.Audience,

                // Ordinary tests never hit the rate limits; RateLimitingTests set small ones.
                ["RateLimiting:Authenticated:PermitLimit"] = "100000",
                ["RateLimiting:Anonymous:PermitLimit"] = "100000",
                ["RateLimiting:Purchase:PermitLimit"] = "100000",
                ["RateLimiting:CheckIn:PermitLimit"] = "100000",

                // The slow sandbox token really delays in Development; ordinary tests only need it to fail the call.
                ["Payments:SimulatedSlowDelayMilliseconds"] = "0",

                // Ordinary tests never see a background run; job tests turn the jobs on with their own settings (R81).
                ["Jobs:Enabled"] = "false",
            };
            if (AllowsLocalKeys)
            {
                settings[$"{BearerSection}:ValidIssuer"] = TestTokens.Issuer;
                settings[$"{BearerSection}:SigningKeys:0:Issuer"] = TestTokens.Issuer;
                settings[$"{BearerSection}:SigningKeys:0:Value"] = TestTokens.KeyBase64;
            }
            else
            {
                settings[$"{BearerSection}:Authority"] = PlaceholderAuthority;

                // The simulated provider is refused outside Development and Testing; this placeholder is never called.
                settings["Payments:Provider"] = "Http";
                settings["Payments:BaseUrl"] = PlaceholderPaymentsUrl;
                settings["Payments:ApiKey"] = "placeholder-test-key";
            }

            foreach (var (key, value) in EffectiveCacheSettings(_options))
            {
                settings[key] = value;
            }

            // The suite's messaging mode (ACME_TEST_MESSAGING), then the test's own settings over it.
            foreach (var (key, value) in MessagingSettings)
            {
                settings[key] = value;
            }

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
            if (!AllowsLocalKeys)
            {
                // The validated settings stay as production sees them; the test key is trusted in code, with a
                // fixed provider configuration so no metadata is ever fetched from the placeholder authority.
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt =>
                {
                    var configuration = new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer };
                    configuration.SigningKeys.Add(TestTokens.Key);
                    jwt.Configuration = configuration;
                    jwt.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                    jwt.TokenValidationParameters.ValidIssuer = TestTokens.Issuer;
                    jwt.TokenValidationParameters.IssuerSigningKey = TestTokens.Key;
                });
            }

            _options.ConfigureServices?.Invoke(services);
        });
    }

    /// <summary>
    /// Deletes every row (keeping the migration history) so each test starts from an empty database, then
    /// re-inserts organizers A (the default) and B. The append-only triggers on <c>audit_records</c> would
    /// refuse the delete, so this connection first sets <c>session_replication_role = replica</c>, which turns
    /// user triggers off for this session only and needs the superuser the test container provides. Nothing in
    /// <c>src/</c> does this (plan.md "Test reset").
    /// </summary>
    public async Task ResetDatabaseAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", connection))
        {
            await replica.ExecuteNonQueryAsync();
        }

        _respawner ??= await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            SchemasToInclude = ["public"],
            TablesToIgnore = [new Table("__EFMigrationsHistory"), new Table("cache_epoch")],
        });

        // With messaging on, this host's relay, consumers and dispatcher may still be writing the last test's rows. Respawn deletes table by
        // table, so Postgres can pick it as the victim of a deadlock (40P01) against such a writer; the delete is repeatable, so try again.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _respawner.ResetAsync(connection);
                break;
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.DeadlockDetected && attempt < 8)
            {
                await Task.Delay(100 * attempt);
            }
        }

        await using (var origin = new NpgsqlCommand("SET session_replication_role = origin", connection))
        {
            await origin.ExecuteNonQueryAsync();
        }

        Payments.Reset();
        if (PostgresFixture.Current.MailpitStarted)
        {
            await new MailpitClient(PostgresFixture.Current.MailpitApiUrl).ClearAsync();
        }

        if (CacheEnabled)
        {
            await PostgresFixture.Current.FlushRedisAsync();
        }

        if (MessagingMode == MessagingTestMode.Rabbit)
        {
            await PostgresFixture.Current.PurgeRabbitMqAsync();
        }

        await TestData.InsertOrganizerAsync(ConnectionString, TestData.OrganizerA, "Default organizer");
        await TestData.InsertOrganizerAsync(ConnectionString, TestData.OrganizerB, "Organizer B");
    }

    /// <summary>
    /// The mode's settings. Outside Development and Testing the validator refuses SMTP without TLS (the Mailpit way), so those hosts use the
    /// recording email sender instead.
    /// </summary>
    private IReadOnlyDictionary<string, string?> MessagingSettings
    {
        get
        {
            var settings = MessagingTestMode.Settings(MessagingMode, PostgresFixture.Current).ToDictionary(s => s.Key, s => s.Value);
            if (settings.Count > 0 && !AllowsLocalKeys)
            {
                settings["Notifications:Email:Provider"] = "Recording";
            }

            return settings;
        }
    }

    /// <summary>The suite's cache mode (<c>ACME_TEST_CACHE</c>) as settings, then the test's own cache settings over it.</summary>
    private static Dictionary<string, string?> EffectiveCacheSettings(ApiFactoryOptions options)
    {
        var settings = new Dictionary<string, string?> { ["Cache:Enabled"] = "false" };
        foreach (var (key, value) in CacheTestMode.Settings(PostgresFixture.Current.RedisConnectionString))
        {
            settings[key] = value;
        }

        foreach (var (key, value) in options.Settings.Where(s => s.Key.StartsWith("Cache:", StringComparison.Ordinal)))
        {
            settings[key] = value;
        }

        return settings;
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

    /// <summary>One of <see cref="MessagingTestMode"/> for this copy only; null takes the suite's <c>ACME_TEST_MESSAGING</c>.</summary>
    public string? MessagingMode { get; init; }
}
