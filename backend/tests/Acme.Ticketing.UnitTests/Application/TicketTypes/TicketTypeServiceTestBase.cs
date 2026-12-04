using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.TicketTypes;
using Acme.Ticketing.Domain.Venues;
using Acme.Ticketing.UnitTests.Application.Events;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.TicketTypes;

public abstract class TicketTypeServiceTestBase
{
    protected static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    protected static readonly DateTimeOffset EventStart = Now.AddDays(30);

    protected static readonly DateTimeOffset EventEnd = EventStart.AddHours(4);

    protected TicketTypeServiceTestBase()
    {
        Clock = new FakeTimeProvider(Now);
        UnitOfWork.PassThroughTransactions();
        UnitOfWork.PassThroughTransactions<TicketTypeResponse>();
        Orders.GetTicketCountsAsync(default!, default, default).ReturnsForAnyArgs(TicketCounts.None);
        Service = new TicketTypeService(Events, Venues, TicketTypes, Orders, UnitOfWork, Clock);
    }

    protected IEventRepository Events { get; } = Substitute.For<IEventRepository>();

    protected IVenueRepository Venues { get; } = Substitute.For<IVenueRepository>();

    protected ITicketTypeRepository TicketTypes { get; } = Substitute.For<ITicketTypeRepository>();

    protected IOrderRepository Orders { get; } = Substitute.For<IOrderRepository>();

    protected IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

    protected FakeTimeProvider Clock { get; }

    protected TicketTypeService Service { get; }

    protected static CancellationToken Token { get; } = new CancellationTokenSource().Token;

    protected static Venue NewVenue(int capacity = 500) =>
        Venue.Create("Riverside Hall", "Main St 1", null, "Berlin", null, null, "DE", "Europe/Berlin", capacity);

    protected static Event NewEvent(Venue? venue = null) =>
        Event.Create("Spring Jazz Night", null, EventStart, EventEnd, venue, Now);

    protected static TicketType AddGeneral(Event owner, int quantity = 100) =>
        owner.AddTicketType("General admission", null, 25m, "EUR", quantity, null, null, Now);

    /// <summary>The event exists: its lock returns its venue and it loads with its venue and ticket types.</summary>
    protected void ArrangeForChange(Event owner)
    {
        Events.LockAsync(owner.Id, false, Token).Returns(new EventLock(owner.VenueId));
        Events.GetForChangeAsync(owner.Id, Token).Returns(owner);
        if (owner.VenueId is { } venueId)
        {
            Venues.LockAsync(venueId, false, Token).Returns(true);
        }
    }

    protected static CreateTicketTypeCommand CreateCommand(Guid eventId, string name = "VIP", int quantity = 50, string currency = "EUR") =>
        new(eventId, name, null, 80m, currency, quantity, null, null);

    protected static UpdateTicketTypeCommand UpdateCommand(Guid eventId, TicketType ticketType, int? quantity = null, long? version = null) =>
        new(
            eventId,
            ticketType.Id,
            ticketType.Name,
            ticketType.Description,
            30m,
            ticketType.Currency,
            quantity ?? ticketType.Quantity,
            ticketType.SalesStartsAt,
            ticketType.SalesEndsAt,
            version ?? ticketType.Version);
}
