using System.Data;
using System.Text;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

/// <summary>
/// Commits the context and translates provider-specific failures into <see cref="ConflictException"/>,
/// so no layer outside Infrastructure needs to know the database provider (DAT-02, DAT-04, DAT-05; FR-030, FR-225).
/// </summary>
public sealed class UnitOfWork(TicketingDbContext dbContext) : IUnitOfWork
{
    public const string GenericUniqueDetail = "A record with the same unique value already exists.";

    public const string ForeignKeyDetail = "The change refers to data that doesn't exist or is still in use.";

    /// <summary>Unique indexes whose violation has a specific, client-safe detail (research R41).</summary>
    private static readonly Dictionary<string, string> UniqueDetails = new(StringComparer.Ordinal)
    {
        [VenueConfiguration.UniqueNameIndex] = VenueService.DuplicateNameDetail,
        [TicketTypeConfiguration.UniqueNameIndex] = Event.DuplicateTicketTypeNameMessage,
        [CheckInConfiguration.UniqueTicketIndex] = CheckInService.AlreadyCheckedInDetail,
    };

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            var resource = ex.Entries.Count > 0 ? ResourceName(ex.Entries[0].Metadata.ClrType) : "resource";
            throw ConflictException.ConcurrentChange(resource, ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: TicketConfiguration.UniqueCodeIndex,
        })
        {
            // A new ticket code collided (practically impossible); the caller retries once with new codes (R61).
            throw new TicketCodeCollisionException("A generated ticket code is already in use.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique)
        {
            var detail = unique.ConstraintName is { } name && UniqueDetails.TryGetValue(name, out var specific)
                ? specific
                : GenericUniqueDetail;
            throw new ConflictException(detail, ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.CheckViolation })
        {
            throw new ConflictException("The change breaks a data rule enforced by the database.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            throw new ConflictException(ForeignKeyDetail, ex);
        }
    }

    public void DiscardChanges() => dbContext.ChangeTracker.Clear();

    /// <summary>The entity type as words for the 409 detail: <c>Event</c> → "event", <c>TicketType</c> → "ticket type".</summary>
    private static string ResourceName(Type entityType)
    {
        var name = entityType.Name;
        var words = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                words.Append(' ');
            }

            words.Append(char.ToLowerInvariant(name[i]));
        }

        return words.ToString();
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await ExecuteInTransactionAsync<bool>(
            async ct =>
            {
                await work(ct);
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// Read committed, the default (research R40): the row locks taken inside, not the isolation level, serialize
    /// capacity-relevant writers. Rolls back on any exception, even when the request was cancelled.
    /// </summary>
    public async Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (dbContext.Database.CurrentTransaction is not null)
        {
            return await work(cancellationToken);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        T result;
        try
        {
            result = await work(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
