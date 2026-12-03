namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

/// <summary>Guards for the raw row-lock queries (research R40).</summary>
internal static class RowLocks
{
    /// <summary>
    /// A row lock outside an explicit transaction would be released as soon as its statement ends, so the caller would
    /// believe it holds a lock it doesn't. Refuse that programming error instead of running unprotected.
    /// </summary>
    public static void EnsureInTransaction(TicketingDbContext dbContext)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "Row locks must be taken inside IUnitOfWork.ExecuteInTransactionAsync; outside a transaction they are released immediately.");
        }
    }
}
