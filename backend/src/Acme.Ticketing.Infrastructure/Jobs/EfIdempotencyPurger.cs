using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Infrastructure.Idempotency;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Jobs;

/// <summary>
/// <see cref="IIdempotencyPurger"/> (research R76): raw <c>DELETE</c> in chunks of 500 rows, each chunk its own short
/// statement, until the batch size is reached or none is left. Eligible are completed records past their retention and
/// in-progress records whose lease ended more than one full lease ago. <c>FOR UPDATE SKIP LOCKED</c> skips a row a request
/// holds at that moment, so the purge never waits for or changes the outcome of a request (FR-409). It never selects
/// <c>response_body</c>. The statement ignores tenants on purpose (plan.md Complexity Tracking) and uses the application
/// <see cref="TimeProvider"/>, the clock that wrote <c>expires_at</c>.
/// </summary>
public sealed class EfIdempotencyPurger(TicketingDbContext dbContext, IOptions<IdempotencyOptions> options) : IIdempotencyPurger
{
    public const int ChunkSize = 500;

    public async Task<int> PurgeAsync(int batchSize, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var at = Entity.UtcMicroseconds(now);
        var lapsedLeaseBefore = at.AddSeconds(-options.Value.LeaseSeconds);
        var completed = IdempotencyRecord.Completed;
        var inProgress = IdempotencyRecord.InProgress;
        var total = 0;
        while (total < batchSize && !cancellationToken.IsCancellationRequested)
        {
            var chunk = Math.Min(ChunkSize, batchSize - total);
            var deleted = await dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM idempotency_records
                WHERE id IN (
                    SELECT id FROM idempotency_records
                    WHERE (state = {completed} AND expires_at <= {at})
                       OR (state = {inProgress} AND lease_expires_at <= {lapsedLeaseBefore})
                    ORDER BY expires_at, id
                    LIMIT {chunk}
                    FOR UPDATE SKIP LOCKED)
                """,
                cancellationToken);
            total += deleted;
            if (deleted < chunk)
            {
                break;
            }
        }

        return total;
    }
}
