using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Venues;

namespace Acme.Ticketing.Application.Venues;

/// <summary>Venue use cases (US1). Every method takes and forwards a <see cref="CancellationToken"/>.</summary>
public interface IVenueService
{
    Task<VenueResponse> CreateAsync(CreateVenueCommand command, CancellationToken cancellationToken);

    Task<VenueResponse> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<PagedResult<VenueResponse>> ListAsync(ListVenuesQuery query, CancellationToken cancellationToken);

    Task<VenueResponse> UpdateAsync(UpdateVenueCommand command, CancellationToken cancellationToken);

    Task DeleteAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class VenueService(
    IVenueRepository venues,
    IEventRepository events,
    ITimeZoneCatalog timeZones,
    IUnitOfWork unitOfWork) : IVenueService
{
    public const string DuplicateNameDetail = "A venue with this name already exists.";

    private const string Resource = "venue";

    /// <summary>
    /// Resolves the time zone's canonical spelling → domain create (field rules, 400) → name check (409) → save. Two
    /// racing creates both pass the check; the unique index refuses the second with the same 409 (research R41).
    /// </summary>
    public async Task<VenueResponse> CreateAsync(CreateVenueCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var created = Venue.Create(
            command.Name,
            command.AddressLine1,
            command.AddressLine2,
            command.City,
            command.Region,
            command.PostalCode,
            command.Country,
            CanonicalTimeZone(command.TimeZone),
            command.Capacity);

        if (await venues.NameExistsAsync(created.Name, exceptId: null, cancellationToken))
        {
            throw new ConflictException(DuplicateNameDetail);
        }

        venues.Add(created);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return created.ToResponse();
    }

    public async Task<VenueResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        (await FindAsync(id, cancellationToken)).ToResponse();

    public async Task<PagedResult<VenueResponse>> ListAsync(ListVenuesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var (items, totalCount) = await venues.SearchAsync(query, cancellationToken);
        return new PagedResult<VenueResponse>([.. items.Select(v => v.ToResponse())], query.Page, query.PageSize, totalCount);
    }

    /// <summary>
    /// In one transaction: lock the venue exclusively → load → version check (409) → name check (409) → when the
    /// capacity decreases, count the current events that offer more tickets than the new capacity → domain update
    /// (400 when that count is above 0) → save. The exclusive lock waits for, and then blocks, every ticket type
    /// change and event move that relies on this venue's capacity (research R40, R45). Every successful update gets
    /// a new version, even when nothing changed.
    /// </summary>
    public async Task<VenueResponse> UpdateAsync(UpdateVenueCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        return await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (!await venues.LockAsync(command.Id, exclusive: true, ct))
                {
                    throw NotFoundException.For(Resource, command.Id);
                }

                var existing = await FindAsync(command.Id, ct);
                if (existing.Version != command.Version)
                {
                    throw ConflictException.ConcurrentChange(Resource);
                }

                var timeZone = CanonicalTimeZone(command.TimeZone);
                if (await venues.NameExistsAsync(command.Name.Trim(), command.Id, ct))
                {
                    throw new ConflictException(DuplicateNameDetail);
                }

                var eventsOverCapacity = command.Capacity < existing.Capacity
                    ? await events.CountOverCapacityAsync(command.Id, command.Capacity, ct)
                    : 0;

                existing.Update(
                    command.Name,
                    command.AddressLine1,
                    command.AddressLine2,
                    command.City,
                    command.Region,
                    command.PostalCode,
                    command.Country,
                    timeZone,
                    command.Capacity,
                    eventsOverCapacity);
                venues.Update(existing);
                venues.SetOriginalVersion(existing, command.Version);
                await unitOfWork.SaveChangesAsync(ct);
                return existing.ToResponse();
            },
            cancellationToken);
    }

    /// <summary>
    /// In one transaction: lock the venue exclusively → count the current (not deleted) events at it → 409 when any,
    /// otherwise delete it. Deleted events that pointed at it lose their venue through the foreign key (R44, R45).
    /// </summary>
    public Task DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (!await venues.LockAsync(id, exclusive: true, ct))
                {
                    throw NotFoundException.For(Resource, id);
                }

                var inUse = await events.CountAtVenueAsync(id, ct);
                if (inUse > 0)
                {
                    throw new ConflictException($"The venue is used by {inUse} current event(s) and can't be deleted.");
                }

                venues.Remove(await FindAsync(id, ct));
                await unitOfWork.SaveChangesAsync(ct);
            },
            cancellationToken);

    private string CanonicalTimeZone(string? timeZone) =>
        timeZones.TryGetCanonicalId(timeZone, out var canonical)
            ? canonical
            : throw new DomainValidationException(Venue.Fields.TimeZone, Venue.TimeZoneMessage);

    private async Task<Venue> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await venues.GetByIdAsync(id, cancellationToken) ?? throw NotFoundException.For(Resource, id);
}
