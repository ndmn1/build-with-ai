using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// <see cref="IJobItemFailureStore"/> on <c>job_item_failures</c> (research R72). The statements are raw SQL that name
/// <c>tenant_id</c> explicitly, because they run in the job's own scope, which has no tenant, and write the id, version and
/// stamps themselves with the <c>system</c> actor (plan.md Complexity Tracking). Only the exception type name is stored
/// (FR-410). The clock is the application <see cref="TimeProvider"/>, the same one discovery compares against.
/// </summary>
public sealed class EfJobItemFailureStore(TicketingDbContext dbContext, IOptions<JobsOptions> options, TimeProvider clock) : IJobItemFailureStore
{
    public async Task<int> RecordFailureAsync(string jobName, Guid tenantId, Guid itemId, string errorType, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(jobName);
        ArgumentNullException.ThrowIfNull(errorType);
        var current = await dbContext.Database.SqlQuery<int>(
            $"""
            SELECT consecutive_failures AS "Value" FROM job_item_failures
            WHERE tenant_id = {tenantId} AND job_name = {jobName} AND item_id = {itemId}
            """)
            .ToListAsync(cancellationToken);
        var count = (current.Count == 0 ? 0 : current[0]) + 1;
        var now = Entity.UtcMicroseconds(clock.GetUtcNow());
        var next = now + JobBackoff.ItemBackoff(count, options.Value.ItemBackoffBaseSeconds, options.Value.ItemBackoffMaxSeconds);
        var error = errorType.Length > JobItemFailure.LastErrorMaxLength ? errorType[..JobItemFailure.LastErrorMaxLength] : errorType;
        var id = Guid.CreateVersion7();
        var actor = CurrentUser.SystemUserId;
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO job_item_failures
                (id, tenant_id, job_name, item_id, consecutive_failures, next_attempt_at, last_failed_at, last_error,
                 version, created_at, created_by, updated_at, updated_by)
            VALUES ({id}, {tenantId}, {jobName}, {itemId}, {count}, {next}, {now}, {error},
                    1, {now}, {actor}, {now}, {actor})
            ON CONFLICT (tenant_id, job_name, item_id) DO UPDATE
            SET consecutive_failures = EXCLUDED.consecutive_failures, next_attempt_at = EXCLUDED.next_attempt_at,
                last_failed_at = EXCLUDED.last_failed_at, last_error = EXCLUDED.last_error,
                version = job_item_failures.version + 1, updated_at = {now}, updated_by = {actor}
            """,
            cancellationToken);
        return count;
    }

    public async Task ClearAsync(string jobName, Guid tenantId, Guid itemId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM job_item_failures
            WHERE tenant_id = {tenantId} AND job_name = {jobName} AND item_id = {itemId}
            """,
            cancellationToken);

    public async Task<int> DeleteStaleAsync(DateTimeOffset olderThan, CancellationToken cancellationToken)
    {
        var cutoff = Entity.UtcMicroseconds(olderThan);
        return await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM job_item_failures WHERE updated_at < {cutoff}",
            cancellationToken);
    }
}
