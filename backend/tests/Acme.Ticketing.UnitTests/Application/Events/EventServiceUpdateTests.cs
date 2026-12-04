using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Events;

/// <summary>plan.md "Key design notes" event update path: lock the event, then the new venue, then load (research R40).</summary>
public sealed class EventServiceUpdateTests : EventServiceTestBase
{
    [Fact]
    public async Task Update_of_a_missing_event_throws_not_found_and_loads_nothing()
    {
        var id = Guid.CreateVersion7();
        Repository.LockAsync(id, false, Token).Returns((EventLock?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.UpdateAsync(Command(id, version: 1), Token));

        await Repository.DidNotReceiveWithAnyArgs().GetForChangeAsync(default, default);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_stale_version_throws_conflict_with_the_contract_detail_and_does_not_save()
    {
        var existing = NewEvent();
        ArrangeForChange(existing);

        var conflict = await Should.ThrowAsync<ConflictException>(
            () => Service.UpdateAsync(Command(existing.Id, version: existing.Version + 1), Token));

        conflict.Message.ShouldBe("The event was changed by someone else. Fetch it again and retry.");
        existing.Title.ShouldBe("Spring Jazz Night");
        Repository.DidNotReceiveWithAnyArgs().SetOriginalVersion(default!, default);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_matching_version_updates_sets_the_original_version_and_saves_once()
    {
        var existing = NewEvent();
        ArrangeForChange(existing);
        var command = Command(existing.Id, version: existing.Version) with { Title = "Updated title" };

        var response = await Service.UpdateAsync(command, Token);

        existing.Title.ShouldBe("Updated title");
        Repository.Received(1).SetOriginalVersion(existing, command.Version);
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
        response.Title.ShouldBe("Updated title");
        response.Id.ShouldBe(existing.Id);
        response.Venue.ShouldBeNull();
    }

    [Fact]
    public async Task An_update_with_unchanged_values_still_marks_the_event_modified_before_saving()
    {
        var existing = NewEvent();
        ArrangeForChange(existing);
        var command = new UpdateEventCommand(
            existing.Id, existing.Title, existing.Description, existing.StartsAt, existing.EndsAt, existing.Version);

        await Service.UpdateAsync(command, Token);

        Received.InOrder(() =>
        {
            Repository.Update(existing);
            Repository.SetOriginalVersion(existing, command.Version);
            UnitOfWork.SaveChangesAsync(Token);
        });
    }

    [Fact]
    public async Task Update_runs_in_a_transaction_and_locks_the_event_then_the_venue_before_loading()
    {
        var existing = NewEvent();
        var venue = NewVenue();
        ArrangeForChange(existing);
        ArrangeVenue(venue);
        var command = Command(existing.Id, version: existing.Version) with { VenueId = venue.Id };

        var response = await Service.UpdateAsync(command, Token);

        Received.InOrder(() =>
        {
            UnitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task<EventResponse>>>(), Token);
            Repository.LockAsync(existing.Id, false, Token);
            Venues.LockAsync(venue.Id, false, Token);
            Repository.GetForChangeAsync(existing.Id, Token);
            Venues.GetByIdAsync(venue.Id, Token);
            Repository.Update(existing);
            UnitOfWork.SaveChangesAsync(Token);
        });
        existing.VenueId.ShouldBe(venue.Id);
        response.Venue.ShouldNotBeNull();
        response.Venue.Id.ShouldBe(venue.Id);
        response.Venue.Name.ShouldBe("Riverside Hall");
    }

    [Fact]
    public async Task Update_without_a_venue_takes_no_venue_lock_and_removes_the_venue()
    {
        var existing = Event.Create("Spring Jazz Night", null, Now.AddDays(30), Now.AddDays(30).AddHours(3), NewVenue(), Now);
        ArrangeForChange(existing);

        await Service.UpdateAsync(Command(existing.Id, version: existing.Version), Token);

        await Venues.DidNotReceiveWithAnyArgs().LockAsync(default, default, default);
        existing.VenueId.ShouldBeNull();
    }

    [Fact]
    public async Task An_unknown_or_foreign_venue_is_reported_as_venue_not_found_and_nothing_is_saved()
    {
        var existing = NewEvent();
        ArrangeForChange(existing);
        var venueId = Guid.CreateVersion7();
        Venues.LockAsync(venueId, false, Token).Returns(false);

        var exception = await Should.ThrowAsync<DomainValidationException>(
            () => Service.UpdateAsync(Command(existing.Id, version: existing.Version) with { VenueId = venueId }, Token));

        exception.Field.ShouldBe(Event.Fields.VenueId);
        exception.Message.ShouldBe(EventService.VenueNotFoundMessage);
        await Venues.DidNotReceiveWithAnyArgs().GetByIdAsync(default, default);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_stale_version_is_reported_before_a_missing_venue()
    {
        var existing = NewEvent();
        ArrangeForChange(existing);
        var venueId = Guid.CreateVersion7();
        Venues.LockAsync(venueId, false, Token).Returns(false);

        await Should.ThrowAsync<ConflictException>(
            () => Service.UpdateAsync(Command(existing.Id, version: existing.Version + 1) with { VenueId = venueId }, Token));
    }

    [Fact]
    public async Task A_venue_too_small_for_the_tickets_offered_is_refused()
    {
        var existing = NewEvent();
        existing.AddTicketType("General admission", null, 25m, "EUR", 800, null, null, Now);
        ArrangeForChange(existing);
        var small = NewVenue("Small Hall", 500);
        ArrangeVenue(small);

        var exception = await Should.ThrowAsync<DomainValidationException>(
            () => Service.UpdateAsync(Command(existing.Id, version: existing.Version) with { VenueId = small.Id }, Token));

        exception.Field.ShouldBe("venueId");
        exception.Message.ShouldBe("The event offers 800 tickets but the venue holds 500.");
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_missing_event_after_locking_throws_not_found()
    {
        var id = Guid.CreateVersion7();
        Repository.LockAsync(id, false, Token).Returns(new EventLock(null));
        Repository.GetForChangeAsync(id, Token).Returns((Event?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.UpdateAsync(Command(id, version: 1), Token));
    }

    private static UpdateEventCommand Command(Guid id, long version) =>
        new(id, "Spring Jazz Night", null, Now.AddDays(40), Now.AddDays(40).AddHours(2), version);
}
