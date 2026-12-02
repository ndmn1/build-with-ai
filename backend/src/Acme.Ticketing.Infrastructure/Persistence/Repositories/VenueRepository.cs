using System.Diagnostics.CodeAnalysis;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Venues;
using Acme.Ticketing.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Repositories;

public sealed class VenueRepository(TicketingDbContext dbContext, ITenantContext tenantContext)
    : Repository<Venue>(dbContext), IVenueRepository
{
    /// <summary>
    /// <c>FOR UPDATE</c> / <c>FOR SHARE</c> cannot be expressed in LINQ, so this raw SQL names the tenant itself instead
    /// of relying on the named query filter (plan.md Complexity Tracking). It returns only whether the row exists; a
    /// foreign or unknown venue matches no row and takes no lock.
    /// </summary>
    public async Task<bool> LockAsync(Guid id, bool exclusive, CancellationToken cancellationToken)
    {
        RowLocks.EnsureInTransaction(DbContext);
        var tenantId = tenantContext.TenantId;

        var query = exclusive
            ? DbContext.Database.SqlQuery<int>(
                $"""
                SELECT 1 AS "Value" FROM venues WHERE id = {id} AND tenant_id = {tenantId} FOR UPDATE
                """)
            : DbContext.Database.SqlQuery<int>(
                $"""
                SELECT 1 AS "Value" FROM venues WHERE id = {id} AND tenant_id = {tenantId} FOR SHARE
                """);

        return (await query.ToListAsync(cancellationToken)).Count > 0;
    }

    /// <summary>Compares the generated <c>normalized_name</c> column, so the unique index answers it (research R41).</summary>
    public Task<bool> NameExistsAsync(string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        var normalized = name.Trim().ToLowerInvariant();

        return Set.AnyAsync(
            v => EF.Property<string>(v, VenueConfiguration.NormalizedName) == normalized && (exceptId == null || v.Id != exceptId),
            cancellationToken);
    }

    /// <summary>
    /// Name is a trimmed, case-insensitive contains; city a case-insensitive exact match; country an exact code; the
    /// sort field is allow-listed and always tie-broken by ID. Count and page are two queries (research R47).
    /// </summary>
    [SuppressMessage("Globalization", "CA1304:Specify CultureInfo", Justification = "Translated to SQL lower(); no .NET culture is involved.")]
    [SuppressMessage("Globalization", "CA1311:Specify a culture or use an invariant version", Justification = "Translated to SQL lower(); no .NET culture is involved.")]
    [SuppressMessage("Performance", "CA1862:Use the 'StringComparison' method overloads", Justification = "String comparison overloads do not translate to SQL; lower() does, on every provider.")]
    public async Task<(IReadOnlyList<Venue> Items, int TotalCount)> SearchAsync(ListVenuesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var venues = Set.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Name))
        {
            var name = query.Name.Trim().ToLowerInvariant();
            venues = venues.Where(v => EF.Property<string>(v, VenueConfiguration.NormalizedName).Contains(name));
        }

        if (!string.IsNullOrWhiteSpace(query.City))
        {
            var city = query.City.Trim().ToLowerInvariant();
            venues = venues.Where(v => v.City.ToLower() == city);
        }

        if (!string.IsNullOrWhiteSpace(query.Country))
        {
            var country = query.Country.Trim().ToUpperInvariant();
            venues = venues.Where(v => v.Country == country);
        }

        var total = await venues.CountAsync(cancellationToken);
        if (new PageRequest(query.Page, query.PageSize).SkipWithin(total) is not { } skip)
        {
            return ([], total);
        }

        var ordered = (query.SortField, query.SortDescending) switch
        {
            (VenueSortField.City, false) => venues.OrderBy(v => v.City),
            (VenueSortField.City, true) => venues.OrderByDescending(v => v.City),
            (VenueSortField.CreatedAt, false) => venues.OrderBy(v => v.CreatedAt),
            (VenueSortField.CreatedAt, true) => venues.OrderByDescending(v => v.CreatedAt),
            (VenueSortField.Name, true) => venues.OrderByDescending(v => v.Name),
            _ => venues.OrderBy(v => v.Name),
        };

        var items = await ordered
            .ThenBy(v => v.Id)
            .Skip(skip)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }
}
