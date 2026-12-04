using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Venues;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Events;

public abstract class EventServiceTestBase
{
    protected static readonly DateTimeOffset Now = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);

    protected EventServiceTestBase()
    {
        Clock = new FakeTimeProvider(Now);
        UnitOfWork.PassThroughTransactions();
        UnitOfWork.PassThroughTransactions<EventResponse>();
        Service = new EventService(Repository, Venues, Orders, UnitOfWork, Clock);
    }

    protected IEventRepository Repository { get; } = Substitute.For<IEventRepository>();

    protected IVenueRepository Venues { get; } = Substitute.For<IVenueRepository>();

    protected IOrderRepository Orders { get; } = Substitute.For<IOrderRepository>();

    protected IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

    protected FakeTimeProvider Clock { get; }

    protected EventService Service { get; }

    protected static CancellationToken Token { get; } = new CancellationTokenSource().Token;

    protected static Event NewEvent(string title = "Spring Jazz Night") =>
        Event.Create(title, "An evening of live jazz.", Now.AddDays(30), Now.AddDays(30).AddHours(3), null, Now);

    protected static Venue NewVenue(string name = "Riverside Hall", int capacity = 500) =>
        Venue.Create(name, "Main St 1", null, "Berlin", null, null, "DE", "Europe/Berlin", capacity);

    /// <summary>Arranges the event lock and the tracked load for <paramref name="existing"/>, as the update path needs.</summary>
    protected void ArrangeForChange(Event existing)
    {
        Repository.LockAsync(existing.Id, false, Arg.Any<CancellationToken>()).Returns(new EventLock(existing.VenueId));
        Repository.GetForChangeAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);
    }

    /// <summary>Arranges a venue that exists for the caller's organizer: its lock succeeds and it loads.</summary>
    protected void ArrangeVenue(Venue venue)
    {
        Venues.LockAsync(venue.Id, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(true);
        Venues.GetByIdAsync(venue.Id, Arg.Any<CancellationToken>()).Returns(venue);
    }
}

/// <summary>Makes a substitute unit of work run transaction delegates directly, with the caller's token.</summary>
internal static class UnitOfWorkSubstituteExtensions
{
    public static void PassThroughTransactions(this IUnitOfWork unitOfWork)
    {
        unitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<CancellationToken, Task>>()(call.Arg<CancellationToken>()));

        // The generic overload is set up per result type by the tests that need it (see PassThroughTransactions<T>).
    }

    public static void PassThroughTransactions<T>(this IUnitOfWork unitOfWork)
    {
        unitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task<T>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<CancellationToken, Task<T>>>()(call.Arg<CancellationToken>()));
    }
}
