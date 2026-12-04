using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Infrastructure.Jobs;
using Acme.Ticketing.Infrastructure.Payments;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>
/// Arrangement for the feature 005 job tests (research R81): a host of its own with a <see cref="FakeTimeProvider"/> and,
/// unless a test asks for them, no running jobs, so a test drives a job directly and waits on nothing. Orders and payment
/// attempts are arranged straight in the database in every state of feature 004.
/// </summary>
public abstract class JobTestBase : IAsyncLifetime
{
    protected const string Holder = "test-holder";

    protected static readonly TimeSpan Skew = TimeSpan.FromSeconds(5);

    protected FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    protected ApiFactory Factory { get; private set; } = null!;

    protected string ConnectionString => Factory.ConnectionString;

    protected SimulatedPaymentGateway Provider => Factory.Payments;

    /// <summary>Settings of this test's host, on top of the defaults of <see cref="ApiFactory"/>.</summary>
    protected virtual IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>();

    /// <summary>True for the fake clock in the application; the jobs themselves run as hosted services only when a test turns them on in <see cref="Settings"/>.</summary>
    protected virtual bool UseFakeClock => true;

    /// <summary>Lets a test replace services of its host, for example a settlement that throws for chosen orders.</summary>
    protected virtual void ConfigureTestServices(IServiceCollection services)
    {
    }

    public virtual async ValueTask InitializeAsync()
    {
        Factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = Settings,
            ConfigureServices = services =>
            {
                if (UseFakeClock)
                {
                    services.AddSingleton<TimeProvider>(Clock);
                }

                ConfigureTestServices(services);
            },
        });
        Factory.CreateClient().Dispose();
        await Factory.ResetDatabaseAsync();
        Factory.Logs.Clear();
    }

    public virtual async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected async Task<(Guid EventId, Guid TypeId)> ArrangeEventAsync(Guid? tenantId = null, int quantity = 100)
    {
        var eventId = await TestData.InsertEventAsync(ConnectionString, tenantId: tenantId);
        var typeId = await TestData.InsertTicketTypeAsync(ConnectionString, eventId, tenantId: tenantId, quantity: quantity);
        return (eventId, typeId);
    }

    /// <summary>An order awaiting payment placed <paramref name="placedMinutesAgo"/> minutes ago, with a 15 minute hold.</summary>
    protected async Task<Guid> InsertAwaitingAsync(
        Guid eventId,
        Guid typeId,
        int placedMinutesAgo,
        Guid? tenantId = null,
        IReadOnlyList<PaymentSpec>? payments = null,
        DateTimeOffset? graceEndsAt = null,
        int quantity = 2,
        int holdMinutes = 15) =>
        await InsertOrderAsync(
            ConnectionString,
            tenantId ?? TestData.OrganizerA,
            eventId,
            "attendee-1",
            "awaiting_payment",
            [new LineSpec(typeId, quantity)],
            holdExpiresAt: Clock.GetUtcNow().AddMinutes(holdMinutes - placedMinutesAgo),
            graceEndsAt: graceEndsAt,
            payments: payments,
            placedAt: Clock.GetUtcNow().AddMinutes(-placedMinutesAgo));

    /// <summary>A paid order with tickets and a succeeded charge (reference <c>ch_1</c>), placed 5 minutes ago.</summary>
    protected async Task<Guid> InsertPaidAsync(Guid eventId, Guid typeId, IReadOnlyList<PaymentSpec>? extra = null, Guid? tenantId = null, Guid? chargeId = null)
    {
        var charge = new PaymentSpec("charge", "succeeded", "pay-key", Clock.GetUtcNow().AddMinutes(-5), "ch_1", Id: chargeId ?? Guid.CreateVersion7());
        return await InsertOrderAsync(
            ConnectionString,
            tenantId ?? TestData.OrganizerA,
            eventId,
            "attendee-1",
            "paid",
            [new LineSpec(typeId, 2)],
            payments: [charge, .. extra ?? []],
            tickets: true,
            placedAt: Clock.GetUtcNow().AddMinutes(-5));
    }

    /// <summary>Makes the sandbox provider hold a charge for <paramref name="paymentId"/>, as if the call had succeeded before the outcome was lost.</summary>
    protected async Task<GatewayResult> ChargeAtProviderAsync(Guid paymentId, Guid orderId, long minorUnits = 5000) =>
        await Provider.ChargeAsync(new ChargeRequest(paymentId.ToString(), minorUnits, "EUR", SimulatedPaymentGateway.SuccessToken, orderId), CancellationToken.None);

    protected Task<string> StatusOfAsync(Guid orderId) =>
        ScalarAsync<string>(ConnectionString, "SELECT status FROM orders WHERE id = @id", orderId);

    protected async Task<IReadOnlyList<string>> AuditActionsAsync(Guid orderId) =>
        [.. (await TestData.ReadAuditRecordsAsync(ConnectionString, orderId)).Select(a => a.Action)];

    protected Task<long> CountAsync(string sql, Guid? id = null) => ScalarAsync<long>(ConnectionString, sql, id);

    /// <summary>Runs a job once in its own scope, holding its lease as <see cref="Holder"/>, at the fake clock's time.</summary>
    protected async Task<JobRunResult> RunJobAsync<TJob>(string name, int batchSize = 200, CancellationToken cancellationToken = default)
        where TJob : IBackgroundJob
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var acquired = await scope.ServiceProvider.GetRequiredService<IJobLeaseStore>().TryAcquireAsync(name, Holder, cancellationToken);
        acquired.ShouldBeOfType<LeaseAcquisition.Acquired>();
        var job = scope.ServiceProvider.GetRequiredService<TJob>();
        var run = new JobRun(Guid.CreateVersion7(), Guid.CreateVersion7().ToString("N"), name, Holder, Clock.GetUtcNow(), batchSize, Skew);
        return await job.RunAsync(run, cancellationToken);
    }

    protected Task<JobRunResult> RunExpiryAsync(int batchSize = 200, CancellationToken cancellationToken = default) =>
        RunJobAsync<ExpireOrdersJob>(JobsOptions.OrderExpiryName, batchSize, cancellationToken);

    protected Task<JobRunResult> RunSettlementAsync(int batchSize = 200, CancellationToken cancellationToken = default) =>
        RunJobAsync<SettlePaymentsJob>(JobsOptions.PaymentSettlementName, batchSize, cancellationToken);

    protected Task<JobRunResult> RunPurgeAsync(int batchSize = 5000, CancellationToken cancellationToken = default) =>
        RunJobAsync<PurgeIdempotencyJob>(JobsOptions.IdempotencyPurgeName, batchSize, cancellationToken);

    /// <summary>Runs <paramref name="action"/> with a store from a fresh scope of the host.</summary>
    protected async Task<TResult> WithScopeAsync<TService, TResult>(Func<TService, Task<TResult>> action)
        where TService : notnull
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    /// <summary>
    /// A hosted service for one job with settings of its own, independent of the host's (which has the jobs off), so a test
    /// runs the real loop, with real waits, over the shared database. Start it, then wait on the lease row.
    /// </summary>
    protected JobHostedService CreateJobService(string name, JobsOptions settings, IServiceProvider? services = null)
    {
        var provider = services ?? Factory.Services;
        Func<JobsOptions, JobOptions> select = name switch
        {
            JobsOptions.OrderExpiryName => o => o.OrderExpiry,
            JobsOptions.PaymentSettlementName => o => o.PaymentSettlement,
            _ => o => o.IdempotencyPurge,
        };
        var type = name switch
        {
            JobsOptions.OrderExpiryName => typeof(ExpireOrdersJob),
            JobsOptions.PaymentSettlementName => typeof(SettlePaymentsJob),
            _ => typeof(PurgeIdempotencyJob),
        };
        return new JobHostedService(
            name,
            type,
            select,
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IHostApplicationLifetime>(),
            Options.Create(settings),
            provider.GetRequiredService<JobTelemetry>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<JobHostedService>>());
    }

    /// <summary>Settings for tests of the loop: the shortest interval, and the given retry and alert counts.</summary>
    protected static JobsOptions LoopSettings(int runRetryLimit = 0, int runFailuresBeforeAlert = 5, int leaseSeconds = 30) => new()
    {
        Enabled = true,
        LeaseSeconds = leaseSeconds,
        RunRetryLimit = runRetryLimit,
        RunRetryBaseSeconds = 1,
        RunFailuresBeforeAlert = runFailuresBeforeAlert,
        OrderExpiry = new JobOptions { IntervalSeconds = JobOptions.MinIntervalSeconds, BatchSize = 200 },
        PaymentSettlement = new JobOptions { IntervalSeconds = JobOptions.MinIntervalSeconds, BatchSize = 200 },
        IdempotencyPurge = new JobOptions { IntervalSeconds = JobOptions.MinIntervalSeconds, BatchSize = 5000 },
    };

    /// <summary>Polls until <paramref name="condition"/> holds, or fails the test after <paramref name="timeout"/>.</summary>
    protected static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan? timeout = null, string? because = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(because ?? "The condition did not hold in time.");
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    protected Task<string?> LeaseAsync(string name, string column) =>
        ScalarAsync<string?>(ConnectionString, $"SELECT {column}::text FROM job_leases WHERE name = '{name}'");
}
