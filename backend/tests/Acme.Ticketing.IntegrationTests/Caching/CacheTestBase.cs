using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>Counts the SELECT statements the app sends, per table, and can hold one of them after it ran (feature 011 research R110, R111).</summary>
public sealed class QueryCounter : DbCommandInterceptor
{
    private readonly List<string> _selects = [];
    private TaskCompletionSource? _holdUntil;
    private TaskCompletionSource? _held;
    private string? _holdFragment;

    /// <summary>A delay added before every statement that mentions a table, to widen the window of a burst.</summary>
    public (string Fragment, TimeSpan Delay)? Slow { get; set; }

    public int Count(string table)
    {
        lock (_selects)
        {
            return _selects.Count(s => s.Contains($"FROM {table} ", StringComparison.OrdinalIgnoreCase) || s.Contains($"FROM \"{table}\" ", StringComparison.OrdinalIgnoreCase));
        }
    }

    public void Reset()
    {
        lock (_selects)
        {
            _selects.Clear();
        }
    }

    /// <summary>Holds the next statement on <paramref name="fragment"/> after it ran, until <see cref="ReleaseHeld"/>. Returns a task that completes when it is held.</summary>
    public Task HoldNext(string fragment)
    {
        _holdUntil = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _holdFragment = fragment;
        return _held.Task;
    }

    public void ReleaseHeld() => _holdUntil?.TrySetResult();

    public override async ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
        System.Data.Common.DbCommand command,
        CommandEventData eventData,
        InterceptionResult<System.Data.Common.DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
        {
            lock (_selects)
            {
                _selects.Add(command.CommandText.Replace('\n', ' ').Replace('\r', ' ') + " ");
            }

            if (Slow is { } slow && command.CommandText.Contains(slow.Fragment, StringComparison.OrdinalIgnoreCase))
            {
                await Task.Delay(slow.Delay, cancellationToken);
            }
        }

        return result;
    }

    public override async ValueTask<System.Data.Common.DbDataReader> ReaderExecutedAsync(
        System.Data.Common.DbCommand command,
        CommandExecutedEventData eventData,
        System.Data.Common.DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        if (_holdFragment is { } fragment && command.CommandText.Contains(fragment, StringComparison.OrdinalIgnoreCase) && _holdUntil is { } until)
        {
            _holdFragment = null;
            _held!.TrySetResult();
            await until.Task.WaitAsync(cancellationToken);
        }

        return result;
    }
}

/// <summary>Records the measurements of one app copy's cache meter as lines <c>instrument:tags:value</c>.</summary>
public sealed class CacheMeterCapture : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly List<string> _lines = [];

    public CacheMeterCapture(CacheTelemetry telemetry)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, telemetry.Meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            lock (_lines)
            {
                _lines.Add($"{instrument.Name}:{string.Join(',', tags.ToArray().Select(t => $"{t.Key}={t.Value}"))}:{value}");
            }
        });
        _listener.Start();
    }

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return [.. _lines];
            }
        }
    }

    public int Count(string instrument, string? tagFragment = null) =>
        Lines.Count(l => l.StartsWith(instrument + ":", StringComparison.Ordinal) && (tagFragment is null || l.Contains(tagFragment, StringComparison.Ordinal)));

    public void Clear()
    {
        lock (_lines)
        {
            _lines.Clear();
        }
    }

    public void Dispose() => _listener.Dispose();
}

/// <summary>
/// One app copy with the read cache on (Redis provider, the shared container), its own query counter and meter capture, and the helpers the
/// cache tests share: arranging venues, events and ticket types through the API and reading the six cached reads. <see cref="NewCopy"/>
/// starts a second copy on the same database and Redis, which stands for a second running instance (research R110).
/// </summary>
public abstract class CacheTestBase : IAsyncLifetime
{
    private readonly List<IDisposable> _disposables = [];

    protected CacheCopy Copy { get; private set; } = null!;

    protected ApiFactory Factory => Copy.Factory;

    protected HttpClient Admin => Copy.Admin;

    protected QueryCounter Queries => Copy.Queries;

    protected CacheMeterCapture Meters => Copy.Meters;

    /// <summary>Cache settings of the first copy beyond the defaults (Enabled, Redis, the container).</summary>
    protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>();

    protected virtual Action<IServiceCollection>? ConfigureServices => null;

    public virtual async ValueTask InitializeAsync()
    {
        Copy = NewCopy(Settings, ConfigureServices);
        await Factory.ResetDatabaseAsync();
    }

    public virtual ValueTask DisposeAsync()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }

        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>A copy of the app with the cache on. <paramref name="settings"/> override the defaults; <paramref name="configureServices"/> adds services (for example a clock).</summary>
    protected CacheCopy NewCopy(IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
    {
        var queries = new QueryCounter();
        var merged = new Dictionary<string, string?>
        {
            ["Cache:Enabled"] = "true",
            ["Cache:Provider"] = "Redis",
            ["Cache:Redis:ConnectionString"] = PostgresFixture.Current.RedisConnectionString,
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            merged[key] = value;
        }

        var factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = merged,
            ConfigureServices = services =>
            {
                services.ConfigureDbContext<Acme.Ticketing.Infrastructure.Persistence.TicketingDbContext>(options => options.AddInterceptors(queries));
                configureServices?.Invoke(services);
            },
        });
        var admin = factory.CreateClient(TestTokens.DefaultAdmin());
        var meters = new CacheMeterCapture(factory.Services.GetRequiredService<CacheTelemetry>());
        var copy = new CacheCopy(factory, admin, queries, meters);
        _disposables.Add(copy);
        return copy;
    }

    /// <summary>
    /// Another copy, started and then followed by a database reset: starting a copy seeds the sample data (which also invalidates its
    /// scopes), so a test starts every copy first and arranges its data afterwards.
    /// </summary>
    protected async Task<CacheCopy> StartCopyAsync(IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
    {
        var copy = NewCopy(settings, configureServices);
        await copy.Factory.ResetDatabaseAsync();
        return copy;
    }

    protected static Task<HttpResponseMessage> GetAsync(HttpClient client, string path) => client.GetAsync(path);

    protected static async Task<string> BodyAsync(HttpResponseMessage response) => await response.Content.ReadAsStringAsync();

    protected static async Task<JsonNode> DataAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!;
    }

    protected static async Task<JsonNode> CreatedAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!;
    }

    protected static Task<JsonNode> CreateEventAsync(HttpClient client, string title = "Spring Jazz Night", Guid? venueId = null) =>
        client.PostAsJsonAsync("/api/v1/events", new { title, description = "An evening of live jazz.", startsAt = DateTimeOffset.UtcNow.AddDays(30), endsAt = DateTimeOffset.UtcNow.AddDays(30).AddHours(3), venueId })
            .ContinueWith(t => CreatedAsync(t.Result), TaskScheduler.Default).Unwrap();

    protected static Task<JsonNode> CreateTicketTypeAsync(HttpClient client, Guid eventId, string name = "General admission", decimal price = 10.50m, int quantity = 100) =>
        client.PostAsJsonAsync($"/api/v1/events/{eventId}/ticket-types", new { name, description = (string?)null, price, currency = "EUR", quantity, salesStartsAt = (DateTimeOffset?)null, salesEndsAt = (DateTimeOffset?)null })
            .ContinueWith(t => CreatedAsync(t.Result), TaskScheduler.Default).Unwrap();

    /// <summary>The six reads for one arrangement, as paths.</summary>
    protected static IReadOnlyList<(string Name, string Path, string Table)> SixReads(Guid venueId, Guid eventId, Guid ticketTypeId) =>
    [
        ("venue", $"/api/v1/venues/{venueId}", "venues"),
        ("venue list", "/api/v1/venues?pageSize=50", "venues"),
        ("event", $"/api/v1/events/{eventId}", "events"),
        ("event list", "/api/v1/events?pageSize=50", "events"),
        ("ticket type", $"/api/v1/events/{eventId}/ticket-types/{ticketTypeId}", "ticket_types"),
        ("ticket type list", $"/api/v1/events/{eventId}/ticket-types?pageSize=50", "ticket_types"),
    ];

    /// <summary>A venue, an event at it and a ticket type of the event, created through the API of <paramref name="client"/>.</summary>
    protected static async Task<(Guid VenueId, Guid EventId, Guid TicketTypeId)> ArrangeAsync(HttpClient client)
    {
        var venue = await client.CreateVenueAsync();
        var venueId = venue["id"]!.GetValue<Guid>();
        var ev = await CreateEventAsync(client, venueId: venueId);
        var eventId = ev["id"]!.GetValue<Guid>();
        var type = await CreateTicketTypeAsync(client, eventId);
        return (venueId, eventId, type["id"]!.GetValue<Guid>());
    }
}

/// <summary>One running copy of the app: its factory, administrator client, query counter and meter capture.</summary>
public sealed class CacheCopy(ApiFactory factory, HttpClient admin, QueryCounter queries, CacheMeterCapture meters) : IDisposable
{
    public ApiFactory Factory { get; } = factory;

    public HttpClient Admin { get; } = admin;

    public QueryCounter Queries { get; } = queries;

    public CacheMeterCapture Meters { get; } = meters;

    public void Dispose()
    {
        Meters.Dispose();
        Admin.Dispose();
        Factory.Dispose();
    }
}
