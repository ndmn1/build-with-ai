using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.TicketTypes;

/// <summary>plan.md "Key design notes" ticket type path: locks, 404, stale version 409, aggregate rules, save (research R39, R40).</summary>
public sealed class TicketTypeServiceUpdateDeleteTests : TicketTypeServiceTestBase
{
    [Fact]
    public async Task Update_locks_the_event_then_its_venue_loads_then_marks_only_the_ticket_type_updated()
    {
        var venue = NewVenue();
        var owner = NewEvent(venue);
        var general = AddGeneral(owner);
        ArrangeForChange(owner);

        var response = await Service.UpdateAsync(UpdateCommand(owner.Id, general), Token);

        Received.InOrder(() =>
        {
            UnitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task<TicketTypeResponse>>>(), Token);
            Events.LockAsync(owner.Id, false, Token);
            Venues.LockAsync(venue.Id, false, Token);
            Events.GetForChangeAsync(owner.Id, Token);
            TicketTypes.MarkUpdated(general);
            UnitOfWork.SaveChangesAsync(Token);
        });
        TicketTypes.Received(1).MarkUpdated(general);
        TicketTypes.ReceivedWithAnyArgs(1).MarkUpdated(default!);
        Events.DidNotReceiveWithAnyArgs().Update(default!);
        general.Price.ShouldBe(30m);
        response.Id.ShouldBe(general.Id);
    }

    [Fact]
    public async Task Update_on_an_unknown_event_throws_not_found()
    {
        var eventId = Guid.CreateVersion7();
        Events.LockAsync(eventId, false, Token).Returns((EventLock?)null);
        var owner = NewEvent();
        var general = AddGeneral(owner);

        await Should.ThrowAsync<NotFoundException>(() => Service.UpdateAsync(UpdateCommand(eventId, general), Token));

        await Events.DidNotReceiveWithAnyArgs().GetForChangeAsync(default, default);
    }

    [Fact]
    public async Task Update_of_a_ticket_type_not_in_the_event_throws_not_found()
    {
        var owner = NewEvent();
        AddGeneral(owner);
        ArrangeForChange(owner);
        var otherEvent = NewEvent();
        var foreign = otherEvent.AddTicketType("VIP", null, 80m, "EUR", 5, null, null, Now);

        await Should.ThrowAsync<NotFoundException>(() => Service.UpdateAsync(UpdateCommand(owner.Id, foreign), Token));

        TicketTypes.DidNotReceiveWithAnyArgs().MarkUpdated(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_stale_version_throws_conflict_with_the_contract_detail_and_changes_nothing()
    {
        var owner = NewEvent();
        var general = AddGeneral(owner);
        ArrangeForChange(owner);

        var conflict = await Should.ThrowAsync<ConflictException>(
            () => Service.UpdateAsync(UpdateCommand(owner.Id, general, version: general.Version + 1), Token));

        conflict.Message.ShouldBe("The ticket type was changed by someone else. Fetch it again and retry.");
        general.Price.ShouldBe(25m);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_stale_version_on_an_ended_event_is_a_conflict_not_a_validation_error()
    {
        var owner = NewEvent();
        var general = AddGeneral(owner);
        ArrangeForChange(owner);
        Clock.SetUtcNow(EventEnd.AddDays(1));

        await Should.ThrowAsync<ConflictException>(
            () => Service.UpdateAsync(UpdateCommand(owner.Id, general, version: general.Version + 1), Token));
    }

    [Fact]
    public async Task A_current_version_on_an_ended_event_is_refused_by_the_aggregate()
    {
        var owner = NewEvent();
        var general = AddGeneral(owner);
        ArrangeForChange(owner);
        Clock.SetUtcNow(EventEnd.AddDays(1));

        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.UpdateAsync(UpdateCommand(owner.Id, general), Token));

        exception.Field.ShouldBe("eventId");
        TicketTypes.DidNotReceiveWithAnyArgs().MarkUpdated(default!);
    }

    [Fact]
    public async Task Raising_the_quantity_over_the_venue_capacity_is_refused()
    {
        var owner = NewEvent(NewVenue(capacity: 500));
        var general = AddGeneral(owner, quantity: 400);
        ArrangeForChange(owner);

        var exception = await Should.ThrowAsync<DomainValidationException>(
            () => Service.UpdateAsync(UpdateCommand(owner.Id, general, quantity: 501), Token));

        exception.Message.ShouldBe("The venue holds 500 tickets and this event already offers 0; this change would offer 501.");
        general.Quantity.ShouldBe(400);
    }

    [Fact]
    public async Task Delete_locks_the_event_loads_it_removes_the_ticket_type_and_saves()
    {
        var venue = NewVenue();
        var owner = NewEvent(venue);
        var general = AddGeneral(owner);
        ArrangeForChange(owner);

        await Service.DeleteAsync(owner.Id, general.Id, Token);

        Received.InOrder(() =>
        {
            UnitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Token);
            Events.LockAsync(owner.Id, false, Token);
            Venues.LockAsync(venue.Id, false, Token);
            Events.GetForChangeAsync(owner.Id, Token);
            UnitOfWork.SaveChangesAsync(Token);
        });
        owner.TicketTypes.ShouldBeEmpty();
        Events.DidNotReceiveWithAnyArgs().Update(default!);
    }

    [Fact]
    public async Task Delete_of_a_ticket_type_not_in_the_event_throws_not_found()
    {
        var owner = NewEvent();
        ArrangeForChange(owner);

        await Should.ThrowAsync<NotFoundException>(() => Service.DeleteAsync(owner.Id, Guid.CreateVersion7(), Token));

        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Delete_on_an_unknown_event_throws_not_found()
    {
        var eventId = Guid.CreateVersion7();
        Events.LockAsync(eventId, false, Token).Returns((EventLock?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.DeleteAsync(eventId, Guid.CreateVersion7(), Token));
    }

    [Fact]
    public async Task Delete_on_an_ended_event_is_refused()
    {
        var owner = NewEvent();
        var general = AddGeneral(owner);
        ArrangeForChange(owner);
        Clock.SetUtcNow(EventEnd);

        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.DeleteAsync(owner.Id, general.Id, Token));

        exception.Field.ShouldBe("eventId");
        owner.TicketTypes.ShouldBe([general]);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Update_of_a_ticket_type_that_vanished_from_the_aggregate_throws_not_found()
    {
        var owner = NewEvent();
        var general = AddGeneral(owner);
        ArrangeForChange(owner);
        Events.GetForChangeAsync(owner.Id, Token).Returns((Event?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.UpdateAsync(UpdateCommand(owner.Id, general), Token));
    }

    [Fact]
    public async Task Null_commands_are_refused()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => Service.CreateAsync(null!, Token));
        await Should.ThrowAsync<ArgumentNullException>(() => Service.UpdateAsync(null!, Token));
    }
}
