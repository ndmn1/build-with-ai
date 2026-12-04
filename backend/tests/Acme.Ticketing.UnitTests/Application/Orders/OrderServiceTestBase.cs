using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.TicketTypes;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Orders;

public abstract class OrderServiceTestBase
{
    protected const string Attendee = "attendee-1";

    protected static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    protected OrderServiceTestBase()
    {
        Clock = new FakeTimeProvider(Now);
        User.UserId.Returns(Attendee);
        Stopping.Token.Returns(new CancellationTokenSource().Token);
        var counter = 0;
        Codes.NewCode().Returns(_ => $"CODE{Interlocked.Increment(ref counter):D22}");
        Settlement = new OrderSettlement(
            Orders,
            new PassThroughUnitOfWork(UnitOfWork),
            Codes,
            Gateway,
            Stopping,
            Options.Create(new OrdersOptions()),
            Clock);
        Service = new OrderService(
            Orders,
            Events,
            TicketTypes,
            new PassThroughUnitOfWork(UnitOfWork),
            User,
            Codes,
            Gateway,
            Settlement,
            Stopping,
            Options.Create(new OrdersOptions()),
            Options.Create(new IdempotencyOptions()),
            Clock);
    }

    protected IOrderRepository Orders { get; } = Substitute.For<IOrderRepository>();

    protected IEventRepository Events { get; } = Substitute.For<IEventRepository>();

    protected ITicketTypeRepository TicketTypes { get; } = Substitute.For<ITicketTypeRepository>();

    protected IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

    protected ICurrentUser User { get; } = Substitute.For<ICurrentUser>();

    protected ITicketCodeGenerator Codes { get; } = Substitute.For<ITicketCodeGenerator>();

    protected IPaymentGateway Gateway { get; } = Substitute.For<IPaymentGateway>();

    protected IApplicationStopping Stopping { get; } = Substitute.For<IApplicationStopping>();

    protected FakeTimeProvider Clock { get; }

    protected OrderService Service { get; }

    protected OrderSettlement Settlement { get; }

    protected static CancellationToken Token { get; } = new CancellationTokenSource().Token;

    protected static (Event Owner, TicketType Type) NewEvent(int quantity = 100)
    {
        var owner = Event.Create("Spring Concert", null, Now.AddDays(10), Now.AddDays(10).AddHours(3), null, Now.AddDays(-1));
        return (owner, owner.AddTicketType("General admission", null, 25m, "EUR", quantity, null, null, Now.AddDays(-1)));
    }

    protected static PlaceOrderCommand Command(Event owner, params (Guid Id, int Quantity)[] lines) =>
        new(owner.Id, "Ada Attendee", "ada@example.com", [.. lines.Select(l => new PlaceOrderLine(l.Id, l.Quantity))], "key-1");

    protected void ArrangePlace(Event owner, TicketCounts? counts = null)
    {
        Events.LockAsync(owner.Id, true, Token).Returns(new EventLock(null));
        Events.GetForChangeAsync(owner.Id, Token).Returns(owner);
        TicketTypes.LockAsync(default!, default).ReturnsForAnyArgs(Task.FromResult<IReadOnlyList<Guid>>([]));
        Orders.GetTicketCountsAsync(default!, default, default).ReturnsForAnyArgs(counts ?? TicketCounts.None);
        Orders.FindByRequestKeyAsync(default!, default!, default, default).ReturnsForAnyArgs((Guid?)null);
    }
}
