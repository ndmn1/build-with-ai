using System.Globalization;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.TicketTypes;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.TicketTypes;

public sealed class TicketTypeServiceCreateGetTests : TicketTypeServiceTestBase
{
    [Fact]
    public async Task Create_locks_the_event_then_its_venue_before_loading_and_saves_once()
    {
        var venue = NewVenue();
        var owner = NewEvent(venue);
        ArrangeForChange(owner);

        var response = await Service.CreateAsync(CreateCommand(owner.Id), Token);

        Received.InOrder(() =>
        {
            UnitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task<TicketTypeResponse>>>(), Token);
            Events.LockAsync(owner.Id, false, Token);
            Venues.LockAsync(venue.Id, false, Token);
            Events.GetForChangeAsync(owner.Id, Token);
            UnitOfWork.SaveChangesAsync(Token);
        });
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
        response.EventId.ShouldBe(owner.Id);
        response.Name.ShouldBe("VIP");
        response.Price.ToString(CultureInfo.InvariantCulture).ShouldBe("80.00");
        owner.TicketTypes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Create_never_marks_the_event_changed()
    {
        var owner = NewEvent();
        ArrangeForChange(owner);

        await Service.CreateAsync(CreateCommand(owner.Id), Token);

        Events.DidNotReceiveWithAnyArgs().Update(default!);
        Events.DidNotReceiveWithAnyArgs().SetOriginalVersion(default!, default);
    }

    [Fact]
    public async Task Create_on_an_event_without_a_venue_takes_no_venue_lock()
    {
        var owner = NewEvent();
        ArrangeForChange(owner);

        await Service.CreateAsync(CreateCommand(owner.Id), Token);

        await Venues.DidNotReceiveWithAnyArgs().LockAsync(default, default, default);
    }

    [Fact]
    public async Task Create_on_an_unknown_event_throws_not_found_and_loads_nothing()
    {
        var eventId = Guid.CreateVersion7();
        Events.LockAsync(eventId, false, Token).Returns((EventLock?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.CreateAsync(CreateCommand(eventId), Token));

        await Events.DidNotReceiveWithAnyArgs().GetForChangeAsync(default, default);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Create_over_the_venue_capacity_is_refused_and_not_saved()
    {
        var owner = NewEvent(NewVenue(capacity: 500));
        AddGeneral(owner, quantity: 400);
        ArrangeForChange(owner);

        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.CreateAsync(CreateCommand(owner.Id, quantity: 150), Token));

        exception.Field.ShouldBe("quantity");
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Create_with_a_name_in_use_is_a_domain_conflict()
    {
        var owner = NewEvent();
        AddGeneral(owner);
        ArrangeForChange(owner);

        await Should.ThrowAsync<DomainConflictException>(() => Service.CreateAsync(CreateCommand(owner.Id, name: "general admission"), Token));
    }

    [Fact]
    public async Task Create_uses_the_clock_for_the_ended_event_rule()
    {
        var owner = NewEvent();
        ArrangeForChange(owner);
        Clock.SetUtcNow(EventEnd);

        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.CreateAsync(CreateCommand(owner.Id), Token));

        exception.Field.ShouldBe("eventId");
        exception.Message.ShouldBe(Event.EndedMessage);
    }

    [Fact]
    public async Task Get_checks_the_event_then_returns_the_ticket_type()
    {
        var owner = NewEvent();
        var ticketType = AddGeneral(owner);
        Events.ExistsAsync(owner.Id, Token).Returns(true);
        TicketTypes.GetAsync(owner.Id, ticketType.Id, Token).Returns(ticketType);

        var response = await Service.GetAsync(owner.Id, ticketType.Id, Token);

        Received.InOrder(() =>
        {
            Events.ExistsAsync(owner.Id, Token);
            TicketTypes.GetAsync(owner.Id, ticketType.Id, Token);
        });
        response.Id.ShouldBe(ticketType.Id);
        response.EventId.ShouldBe(owner.Id);
        response.Name.ShouldBe("General admission");
        response.Currency.ShouldBe("EUR");
        response.Quantity.ShouldBe(100);
    }

    [Fact]
    public async Task Get_through_an_unknown_event_throws_not_found_without_reading_ticket_types()
    {
        var eventId = Guid.CreateVersion7();
        Events.ExistsAsync(eventId, Token).Returns(false);

        await Should.ThrowAsync<NotFoundException>(() => Service.GetAsync(eventId, Guid.CreateVersion7(), Token));

        await TicketTypes.DidNotReceiveWithAnyArgs().GetAsync(default, default, default);
    }

    [Fact]
    public async Task Get_of_a_ticket_type_not_in_the_event_throws_not_found()
    {
        var eventId = Guid.CreateVersion7();
        var id = Guid.CreateVersion7();
        Events.ExistsAsync(eventId, Token).Returns(true);
        TicketTypes.GetAsync(eventId, id, Token).Returns((TicketType?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.GetAsync(eventId, id, Token));
    }
}
