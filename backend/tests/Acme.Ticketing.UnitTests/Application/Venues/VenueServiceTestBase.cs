using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Venues;
using Acme.Ticketing.UnitTests.Application.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Venues;

public abstract class VenueServiceTestBase
{
    protected VenueServiceTestBase()
    {
        UnitOfWork.PassThroughTransactions();
        UnitOfWork.PassThroughTransactions<VenueResponse>();

        // A fake catalog: "europe/berlin" in any case resolves to the canonical "Europe/Berlin"; anything else is unknown.
        // The out argument isn't part of the match; the callback sets it.
        TimeZones.TryGetCanonicalId(Arg.Any<string?>(), out _).Returns(call =>
        {
            var known = string.Equals(call.ArgAt<string?>(0)?.Trim(), "Europe/Berlin", StringComparison.OrdinalIgnoreCase);
            call[1] = known ? "Europe/Berlin" : string.Empty;
            return known;
        });

        Service = new VenueService(Venues, Events, TimeZones, UnitOfWork);
    }

    protected IVenueRepository Venues { get; } = Substitute.For<IVenueRepository>();

    protected IEventRepository Events { get; } = Substitute.For<IEventRepository>();

    protected ITimeZoneCatalog TimeZones { get; } = Substitute.For<ITimeZoneCatalog>();

    protected IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

    protected VenueService Service { get; }

    protected static CancellationToken Token { get; } = new CancellationTokenSource().Token;

    protected static Venue NewVenue(string name = "Riverside Hall", int capacity = 500) =>
        Venue.Create(name, "Main St 1", null, "Berlin", null, null, "DE", "Europe/Berlin", capacity);

    protected static CreateVenueCommand CreateCommand(string name = "Riverside Hall", string timeZone = "europe/berlin", int capacity = 500) =>
        new(name, "Main St 1", null, "Berlin", null, "10115", "de", timeZone, capacity);

    protected static UpdateVenueCommand UpdateCommand(Venue venue, string? name = null, int? capacity = null, long? version = null) =>
        new(
            venue.Id,
            name ?? venue.Name,
            "Main St 1",
            null,
            "Berlin",
            null,
            null,
            "DE",
            "Europe/Berlin",
            capacity ?? venue.Capacity,
            version ?? venue.Version);

    /// <summary>The venue exists: the exclusive lock succeeds and it loads.</summary>
    protected void ArrangeExisting(Venue venue)
    {
        Venues.LockAsync(venue.Id, Arg.Any<bool>(), Token).Returns(true);
        Venues.GetByIdAsync(venue.Id, Token).Returns(venue);
    }
}
