using Acme.Ticketing.IntegrationTests.Infrastructure;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>US2, FR-410, research R76: expired idempotency records are deleted in chunks, live ones are kept (T038).</summary>
public sealed class IdempotencyPurgeJobTests : JobTestBase
{
    private Task InsertRecordAsync(string key, string state, string expiresAt, string leaseExpiresAt) =>
        ExecuteAsync(
            ConnectionString,
            $"""
            INSERT INTO idempotency_records (id, tenant_id, caller_id, key, fingerprint, state, lease_expires_at, expires_at,
                                             version, created_at, created_by, updated_at, updated_by)
            VALUES (gen_random_uuid(), '{TestData.OrganizerA}', 'attendee-1', '{key}', '\x01', '{state}',
                    {leaseExpiresAt}, {expiresAt}, 1, now(), 'test', now(), 'test')
            """);

    private async Task<bool> ExistsAsync(string key) =>
        await CountAsync($"SELECT count(*) FROM idempotency_records WHERE key = '{key}'") == 1;

    [Fact]
    public async Task Expired_completed_records_are_deleted_and_live_ones_kept()
    {
        await InsertRecordAsync("old", "completed", "now() - interval '1 minute'", "now() - interval '2 days'");
        await InsertRecordAsync("fresh", "completed", "now() + interval '1 hour'", "now() - interval '1 minute'");

        var result = await RunPurgeAsync();

        result.Changed.ShouldBe(1);
        (await ExistsAsync("old")).ShouldBeFalse();
        (await ExistsAsync("fresh")).ShouldBeTrue();
    }

    [Fact]
    public async Task An_in_progress_record_is_kept_until_a_full_extra_lease_has_passed()
    {
        await InsertRecordAsync("running", "in_progress", "now() - interval '1 minute'", "now() - interval '5 seconds'");
        await InsertRecordAsync("abandoned", "in_progress", "now() - interval '1 hour'", "now() - interval '1 hour'");

        await RunPurgeAsync();

        (await ExistsAsync("running")).ShouldBeTrue();
        (await ExistsAsync("abandoned")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_backlog_is_deleted_in_chunks_up_to_the_batch_size_and_never_the_live_records()
    {
        await ExecuteAsync(
            ConnectionString,
            $"""
            INSERT INTO idempotency_records (id, tenant_id, caller_id, key, fingerprint, state, lease_expires_at, expires_at,
                                             version, created_at, created_by, updated_at, updated_by)
            SELECT gen_random_uuid(), '{TestData.OrganizerA}', 'attendee-1', 'k' || n, '\x01', 'completed',
                   now() - interval '1 day', now() - interval '1 hour' - n * interval '1 second', 1, now(), 'test', now(), 'test'
            FROM generate_series(1, 1300) n
            """);
        await InsertRecordAsync("live", "completed", "now() + interval '1 hour'", "now()");

        var first = await RunPurgeAsync(batchSize: 1000);

        first.Changed.ShouldBe(1000);
        (await CountAsync("SELECT count(*) FROM idempotency_records")).ShouldBe(301);
        (await RunPurgeAsync(batchSize: 1000)).Changed.ShouldBe(300);
        (await CountAsync("SELECT count(*) FROM idempotency_records")).ShouldBe(1);
        (await ExistsAsync("live")).ShouldBeTrue();
    }

    [Fact]
    public async Task Stale_failure_records_are_deleted_by_the_same_run()
    {
        await ExecuteAsync(
            ConnectionString,
            $"""
            INSERT INTO job_item_failures (id, tenant_id, job_name, item_id, consecutive_failures, last_failed_at, next_attempt_at,
                                           last_error, version, created_at, created_by, updated_at, updated_by)
            VALUES (gen_random_uuid(), '{TestData.OrganizerA}', 'payment-settlement', gen_random_uuid(), 3, now(), now(),
                    'X', 1, now(), 'system', now() - interval '8 days', 'system')
            """);

        var result = await RunPurgeAsync();

        result.Changed.ShouldBe(1);
        (await CountAsync("SELECT count(*) FROM job_item_failures")).ShouldBe(0);
    }

    [Fact]
    public async Task A_second_run_over_a_clean_table_changes_nothing()
    {
        await InsertRecordAsync("old", "completed", "now() - interval '1 minute'", "now() - interval '2 days'");
        await RunPurgeAsync();

        (await RunPurgeAsync()).Changed.ShouldBe(0);
    }
}
