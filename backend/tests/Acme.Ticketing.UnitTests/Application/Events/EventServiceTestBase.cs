using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Events;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Events;

public abstract class EventServiceTestBase
{
    protected static readonly DateTimeOffset Now = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);

    protected EventServiceTestBase()
    {
        Clock = new FakeTimeProvider(Now);
        Service = new EventService(Repository, UnitOfWork, Clock);
    }

    protected IEventRepository Repository { get; } = Substitute.For<IEventRepository>();

    protected IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>();

    protected FakeTimeProvider Clock { get; }

    protected EventService Service { get; }

    protected static CancellationToken Token { get; } = new CancellationTokenSource().Token;

    protected static Event NewEvent(string title = "Spring Jazz Night") =>
        Event.Create(title, "An evening of live jazz.", Now.AddDays(30), Now.AddDays(30).AddHours(3), Now);
}
