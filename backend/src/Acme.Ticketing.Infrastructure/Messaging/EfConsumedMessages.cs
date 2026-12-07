using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// The consumed record as an insert inside the caller's transaction. A plain insert that fails on the primary key would abort the
/// PostgreSQL transaction, so the insert is <c>ON CONFLICT DO NOTHING</c> and zero rows means duplicate. Two copies inserting the same
/// key at once: the second waits for the first's commit and then inserts nothing.
/// </summary>
public sealed class EfConsumedMessages(TicketingDbContext dbContext, TimeProvider clock) : IConsumedMessages
{
    public async Task<bool> TryRecordAsync(string consumer, Guid messageId, Guid tenantId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var rows = await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO consumed_messages (consumer, message_id, tenant_id, processed_at)
            VALUES ({consumer}, {messageId}, {tenantId}, {now})
            ON CONFLICT (consumer, message_id) DO NOTHING
            """,
            cancellationToken);
        return rows == 1;
    }
}

/// <summary><see cref="IConsumerTransaction"/> over the scoped context: the consumed insert and the effect share it.</summary>
public sealed class EfConsumerTransaction(TicketingDbContext dbContext) : IConsumerTransaction
{
    private Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? _transaction;

    public async Task BeginAsync(CancellationToken cancellationToken) =>
        _transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null)
        {
            await _transaction.CommitAsync(cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();
            _transaction = null;
            dbContext.ChangeTracker.Clear();
        }
    }
}
