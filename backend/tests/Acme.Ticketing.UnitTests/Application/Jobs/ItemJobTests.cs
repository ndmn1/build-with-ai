using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Acme.Ticketing.UnitTests.Application.Jobs;

/// <summary>The item loop of research R70 with its classification rules (T006).</summary>
public sealed class ItemJobTests
{
    private const string Holder = "copy-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    private readonly IJobLeaseStore _leases = Substitute.For<IJobLeaseStore>();
    private readonly IJobItemFailureStore _failures = Substitute.For<IJobItemFailureStore>();
    private readonly IJobEvents _events = Substitute.For<IJobEvents>();
    private readonly RecordingScopes _scopes = new();
    private readonly JobsOptions _settings = new();
    private readonly FakeJob _job;
    private readonly JobRun _run = new(Guid.CreateVersion7(), "run-correlation", "fake-job", Holder, Now, 10, TimeSpan.FromSeconds(5));

    public ItemJobTests()
    {
        _leases.RenewAsync("fake-job", Holder, Arg.Any<CancellationToken>()).Returns(true);
        _failures.RecordFailureAsync(default!, default, default, default!, default).ReturnsForAnyArgs(1);
        _job = new FakeJob(_leases, _failures, _scopes, Options.Create(_settings), _events);
    }

    [Fact]
    public async Task Changed_counts_as_changed_and_clears_the_failure_record()
    {
        var item = _job.Add(SettlementResult.Changed);

        var result = await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        result.ShouldBe(new JobRunResult(1, 1, 0, 0, false));
        await _failures.Received(1).ClearAsync("fake-job", item.TenantId, item.ItemId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Nothing_to_do_counts_as_skipped_and_clears_the_failure_record()
    {
        var item = _job.Add(SettlementResult.NothingToDo);

        var result = await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        result.ShouldBe(new JobRunResult(1, 0, 1, 0, false));
        await _failures.Received(1).ClearAsync("fake-job", item.TenantId, item.ItemId, Arg.Any<CancellationToken>());
        _events.Received(1).ItemSkipped("fake-job", item.ItemId, "settled");
    }

    [Fact]
    public async Task An_unreachable_provider_is_skipped_without_a_failure_record()
    {
        var item = _job.Add(SettlementResult.ProviderUnreachable);

        var result = await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        result.ShouldBe(new JobRunResult(1, 0, 1, 0, false));
        await _failures.DidNotReceiveWithAnyArgs().RecordFailureAsync(default!, default, default, default!, default);
        await _failures.DidNotReceiveWithAnyArgs().ClearAsync(default!, default, default, default);
        _events.Received(1).ItemSkipped("fake-job", item.ItemId, "provider-unreachable");
    }

    [Fact]
    public async Task A_lost_race_is_skipped_without_a_failure_record()
    {
        var item = _job.Add(ConflictException.ConcurrentChange("order"));

        var result = await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        result.ShouldBe(new JobRunResult(1, 0, 1, 0, false));
        await _failures.DidNotReceiveWithAnyArgs().RecordFailureAsync(default!, default, default, default!, default);
        _events.Received(1).ItemSkipped("fake-job", item.ItemId, "lost-race");
    }

    [Fact]
    public async Task A_conflict_that_is_not_a_concurrent_change_is_a_failure()
    {
        _job.Add(new ConflictException("a broken rule"));

        var result = await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        result.Failed.ShouldBe(1);
    }

    [Fact]
    public async Task Any_other_exception_fails_that_item_records_it_and_the_other_items_still_run()
    {
        var bad = _job.Add(new InvalidOperationException("boom"));
        var good = _job.Add(SettlementResult.Changed);

        var result = await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        result.ShouldBe(new JobRunResult(2, 1, 0, 1, false));
        await _failures.Received(1).RecordFailureAsync("fake-job", bad.TenantId, bad.ItemId, nameof(InvalidOperationException), Arg.Any<CancellationToken>());
        _events.Received(1).ItemFailed("fake-job", bad.ItemId, bad.TenantId, Arg.Any<InvalidOperationException>());
        _job.Handled.ShouldBe([bad, good]);
    }

    [Fact]
    public async Task A_failure_of_discovery_fails_the_run()
    {
        _job.DiscoveryError = new TimeoutException();

        await Should.ThrowAsync<TimeoutException>(() => _job.RunAsync(_run, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_failure_of_the_lease_renewal_fails_the_run()
    {
        _job.Add(SettlementResult.Changed);
        _leases.RenewAsync("fake-job", Holder, Arg.Any<CancellationToken>()).ThrowsAsync(new TimeoutException());

        await Should.ThrowAsync<TimeoutException>(() => _job.RunAsync(_run, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_failure_to_record_the_result_fails_the_run()
    {
        _job.Add(new InvalidOperationException("boom"));
        _failures.RecordFailureAsync(default!, default, default, default!, default).ThrowsAsyncForAnyArgs(new TimeoutException());

        await Should.ThrowAsync<TimeoutException>(() => _job.RunAsync(_run, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_lost_lease_stops_the_run_as_aborted_before_the_next_item()
    {
        _job.Add(SettlementResult.Changed);
        _leases.RenewAsync("fake-job", Holder, Arg.Any<CancellationToken>()).Returns(false);

        var result = await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        result.Aborted.ShouldBeTrue();
        _job.Handled.ShouldBeEmpty();
        _events.Received(1).LeaseLost("fake-job");
    }

    [Fact]
    public async Task A_cancelled_token_between_items_stops_the_run_as_aborted_without_starting_another_item()
    {
        using var source = new CancellationTokenSource();
        var first = _job.Add(SettlementResult.Changed);
        _job.AfterHandle = _ => source.Cancel();
        _job.Add(SettlementResult.Changed);

        var result = await _job.RunAsync(_run, source.Token);

        result.ShouldBe(new JobRunResult(2, 1, 0, 0, true));
        _job.Handled.ShouldBe([first]);
    }

    [Fact]
    public async Task A_cancellation_while_stopping_is_aborted_not_failed()
    {
        using var source = new CancellationTokenSource();
        _job.Add(new OperationCanceledException());
        _job.BeforeHandle = _ => source.Cancel();

        var result = await _job.RunAsync(_run, source.Token);

        result.Aborted.ShouldBeTrue();
        result.Failed.ShouldBe(0);
        await _failures.DidNotReceiveWithAnyArgs().RecordFailureAsync(default!, default, default, default!, default);
    }

    [Fact]
    public async Task A_cancellation_from_the_host_stopping_token_is_aborted_even_if_the_run_token_is_not_cancelled_yet()
    {
        _job.Add(new TaskCanceledException());

        var result = await _job.RunAsync(_run, CancellationToken.None);

        result.Aborted.ShouldBeTrue();
        result.Failed.ShouldBe(0);
        await _failures.DidNotReceiveWithAnyArgs().RecordFailureAsync(default!, default, default, default!, default);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(10, true)]
    [InlineData(15, true)]
    public async Task The_alert_is_logged_exactly_at_the_threshold_and_at_each_further_multiple(int count, bool alert)
    {
        var item = _job.Add(new InvalidOperationException("boom"));
        _failures.RecordFailureAsync("fake-job", item.TenantId, item.ItemId, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(count);

        await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        _events.Received(alert ? 1 : 0).ItemFailing("fake-job", item.ItemId, item.TenantId, count, nameof(InvalidOperationException));
    }

    [Fact]
    public async Task Every_item_runs_through_the_tenant_scope_factory_with_its_tenant_and_the_run_correlation_id()
    {
        var a = _job.Add(SettlementResult.Changed);
        var b = _job.Add(SettlementResult.Changed);

        await _job.RunAsync(_run, TestContext.Current.CancellationToken);

        _scopes.Calls.ShouldBe([(a.TenantId, "run-correlation"), (b.TenantId, "run-correlation")]);
    }

    private sealed class RecordingScopes : ITenantScopeFactory
    {
        private readonly IServiceProvider _provider = Substitute.For<IServiceProvider>();

        public List<(Guid TenantId, string CorrelationId)> Calls { get; } = [];

        public Task<T> RunAsync<T>(Guid tenantId, string correlationId, Func<IServiceProvider, Task<T>> work)
        {
            Calls.Add((tenantId, correlationId));
            return work(_provider);
        }
    }

    private sealed class FakeJob(
        IJobLeaseStore leases,
        IJobItemFailureStore failures,
        ITenantScopeFactory scopes,
        IOptions<JobsOptions> options,
        IJobEvents events) : ItemJob(leases, failures, scopes, options, events)
    {
        private readonly List<(JobItem Item, object Outcome)> _items = [];

        public override string Name => "fake-job";

        public Exception? DiscoveryError { get; set; }

        public List<JobItem> Handled { get; } = [];

        public Action<JobItem>? BeforeHandle { get; set; }

        public Action<JobItem>? AfterHandle { get; set; }

        public JobItem Add(object outcome)
        {
            var item = new JobItem(Guid.CreateVersion7(), Guid.CreateVersion7());
            _items.Add((item, outcome));
            return item;
        }

        protected override Task<IReadOnlyList<JobItem>> DiscoverAsync(JobRun run, CancellationToken cancellationToken) =>
            DiscoveryError is { } error
                ? throw error
                : Task.FromResult<IReadOnlyList<JobItem>>([.. _items.Select(i => i.Item)]);

        protected override Task<SettlementResult> HandleAsync(IServiceProvider scope, JobItem item, JobRun run, CancellationToken cancellationToken)
        {
            BeforeHandle?.Invoke(item);
            Handled.Add(item);
            var outcome = _items.Single(i => i.Item == item).Outcome;
            AfterHandle?.Invoke(item);
            return outcome switch
            {
                SettlementResult result => Task.FromResult(result),
                Exception error => throw error,
                _ => throw new InvalidOperationException(),
            };
        }
    }
}
