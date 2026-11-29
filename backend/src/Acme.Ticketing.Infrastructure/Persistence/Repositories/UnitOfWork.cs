using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

/// <summary>
/// Commits the context and translates provider-specific failures into <see cref="ConflictException"/>,
/// so no layer outside Infrastructure needs to know the database provider (DAT-02, DAT-04, DAT-05; FR-030).
/// </summary>
public sealed class UnitOfWork(TicketingDbContext dbContext) : IUnitOfWork
{
    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            var resource = ex.Entries.Count > 0 ? ex.Entries[0].Metadata.ClrType.Name.ToLowerInvariant() : "resource";
            throw ConflictException.ConcurrentChange(resource, ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("A record with the same unique value already exists.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.CheckViolation })
        {
            throw new ConflictException("The change breaks a data rule enforced by the database.", ex);
        }
    }

    public void DiscardChanges() => dbContext.ChangeTracker.Clear();
}
