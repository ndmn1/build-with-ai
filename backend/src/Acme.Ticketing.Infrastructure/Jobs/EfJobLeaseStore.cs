using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// <see cref="IJobLeaseStore"/> on the <c>job_leases</c> table (research R69). Acquiring is one atomic
/// <c>INSERT … ON CONFLICT DO UPDATE … WHERE</c>: it succeeds when the job is due and its lease lapsed or is already ours,
/// so two copies racing for one due job give exactly one winner. Every time comes from the database clock, so copies with
/// different system clocks agree on who holds a job. The statements write the id, version and stamps themselves with the
/// <c>system</c> actor (constitution IV).
/// </summary>
public sealed class EfJobLeaseStore(TicketingDbContext dbContext, IOptions<JobsOptions> options) : IJobLeaseStore
{
    public async Task<LeaseAcquisition> TryAcquireAsync(string name, string holderId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(holderId);
        var lease = (double)options.Value.LeaseSeconds;
        var id = Guid.CreateVersion7();
        var actor = CurrentUser.SystemUserId;
        var acquired = await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO job_leases
                (id, name, holder_id, lease_expires_at, next_due_at, last_started_at, consecutive_failures,
                 version, created_at, created_by, updated_at, updated_by)
            VALUES ({id}, {name}, {holderId}, now() + ({lease} * interval '1 second'), now(), now(), 0,
                    1, now(), {actor}, now(), {actor})
            ON CONFLICT (name) DO UPDATE
            SET holder_id = EXCLUDED.holder_id, lease_expires_at = EXCLUDED.lease_expires_at, last_started_at = now(),
                version = job_leases.version + 1, updated_at = now(), updated_by = {actor}
            WHERE (job_leases.lease_expires_at <= now() OR job_leases.holder_id = EXCLUDED.holder_id)
              AND job_leases.next_due_at <= now()
            """,
            cancellationToken);
        if (acquired == 1)
        {
            return new LeaseAcquisition.Acquired();
        }

        var state = await dbContext.Database.SqlQuery<LeaseState>(
            $"""
            SELECT next_due_at, lease_expires_at,
                   EXTRACT(EPOCH FROM (next_due_at - now()))::double precision AS due_in_seconds,
                   EXTRACT(EPOCH FROM (lease_expires_at - now()))::double precision AS lease_in_seconds
            FROM job_leases WHERE name = {name}
            """)
            .ToListAsync(cancellationToken);
        if (state.Count == 0)
        {
            return new LeaseAcquisition.Held(DateTimeOffset.UtcNow.AddSeconds(1), TimeSpan.FromSeconds(1));
        }

        var row = state[0];
        return row.DueInSeconds > 0
            ? new LeaseAcquisition.NotDue(row.NextDueAt, TimeSpan.FromSeconds(row.DueInSeconds))
            : new LeaseAcquisition.Held(row.LeaseExpiresAt, TimeSpan.FromSeconds(Math.Max(row.LeaseInSeconds, 0)));
    }

    public async Task<bool> RenewAsync(string name, string holderId, CancellationToken cancellationToken)
    {
        var lease = (double)options.Value.LeaseSeconds;
        var actor = CurrentUser.SystemUserId;
        var renewed = await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE job_leases
            SET lease_expires_at = now() + ({lease} * interval '1 second'),
                version = version + 1, updated_at = now(), updated_by = {actor}
            WHERE name = {name} AND holder_id = {holderId}
            """,
            cancellationToken);
        return renewed == 1;
    }

    public async Task ReleaseAsync(string name, string holderId, JobRunOutcome result, TimeSpan nextDueIn, CancellationToken cancellationToken)
    {
        var text = result switch
        {
            JobRunOutcome.Success => JobLease.Success,
            JobRunOutcome.Failed => JobLease.Failed,
            _ => JobLease.Aborted,
        };
        var failed = result == JobRunOutcome.Failed;
        var succeeded = result == JobRunOutcome.Success;
        var nextDue = nextDueIn.TotalSeconds;
        var actor = CurrentUser.SystemUserId;
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE job_leases
            SET holder_id = NULL, lease_expires_at = now(), last_finished_at = now(), last_result = {text},
                next_due_at = now() + ({nextDue} * interval '1 second'),
                consecutive_failures = CASE WHEN {failed} THEN consecutive_failures + 1 WHEN {succeeded} THEN 0 ELSE consecutive_failures END,
                version = version + 1, updated_at = now(), updated_by = {actor}
            WHERE name = {name} AND holder_id = {holderId}
            """,
            cancellationToken);
    }

    public async Task<int> GetConsecutiveFailuresAsync(string name, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.SqlQuery<int>(
            $"""SELECT consecutive_failures AS "Value" FROM job_leases WHERE name = {name}""")
            .ToListAsync(cancellationToken);
        return rows.Count == 0 ? 0 : rows[0];
    }

    private sealed class LeaseState
    {
        public DateTimeOffset NextDueAt { get; set; }

        public DateTimeOffset LeaseExpiresAt { get; set; }

        public double DueInSeconds { get; set; }

        public double LeaseInSeconds { get; set; }
    }
}
