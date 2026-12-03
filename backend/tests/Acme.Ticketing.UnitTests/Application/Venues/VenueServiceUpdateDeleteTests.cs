using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Common;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Venues;

/// <summary>plan.md "Key design notes": venue update and delete under an exclusive lock (research R40, R45).</summary>
public sealed class VenueServiceUpdateDeleteTests : VenueServiceTestBase
{
    [Fact]
    public async Task Update_locks_the_venue_exclusively_inside_the_transaction_before_reading_it()
    {
        var existing = NewVenue();
        ArrangeExisting(existing);

        await Service.UpdateAsync(UpdateCommand(existing, name: "Renamed"), Token);

        Received.InOrder(() =>
        {
            UnitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task<VenueResponse>>>(), Token);
            Venues.LockAsync(existing.Id, true, Token);
            Venues.GetByIdAsync(existing.Id, Token);
            Venues.NameExistsAsync("Renamed", existing.Id, Token);
            Venues.Update(existing);
            Venues.SetOriginalVersion(existing, existing.Version);
            UnitOfWork.SaveChangesAsync(Token);
        });
    }

    [Fact]
    public async Task Update_replaces_the_fields_and_returns_the_venue()
    {
        var existing = NewVenue(capacity: 500);
        ArrangeExisting(existing);

        var response = await Service.UpdateAsync(UpdateCommand(existing, name: " Renamed ", capacity: 800), Token);

        existing.Name.ShouldBe("Renamed");
        existing.Capacity.ShouldBe(800);
        response.Name.ShouldBe("Renamed");
        response.Capacity.ShouldBe(800);
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
    }

    [Fact]
    public async Task Update_of_a_missing_venue_throws_not_found_and_loads_nothing()
    {
        var existing = NewVenue();
        Venues.LockAsync(existing.Id, true, Token).Returns(false);

        await Should.ThrowAsync<NotFoundException>(() => Service.UpdateAsync(UpdateCommand(existing), Token));

        await Venues.DidNotReceiveWithAnyArgs().GetByIdAsync(default, default);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_stale_version_throws_conflict_with_the_contract_detail_and_does_not_save()
    {
        var existing = NewVenue();
        ArrangeExisting(existing);

        var conflict = await Should.ThrowAsync<ConflictException>(
            () => Service.UpdateAsync(UpdateCommand(existing, name: "Renamed", version: existing.Version + 1), Token));

        conflict.Message.ShouldBe("The venue was changed by someone else. Fetch it again and retry.");
        existing.Name.ShouldBe("Riverside Hall");
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Renaming_onto_another_venues_name_throws_conflict()
    {
        var existing = NewVenue();
        ArrangeExisting(existing);
        Venues.NameExistsAsync("Blue Note Club", existing.Id, Token).Returns(true);

        var conflict = await Should.ThrowAsync<ConflictException>(() => Service.UpdateAsync(UpdateCommand(existing, name: "Blue Note Club"), Token));

        conflict.Message.ShouldBe(VenueService.DuplicateNameDetail);
        existing.Name.ShouldBe("Riverside Hall");
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Lowering_the_capacity_counts_the_events_over_it_and_refuses_when_any()
    {
        var existing = NewVenue(capacity: 500);
        ArrangeExisting(existing);
        Events.CountOverCapacityAsync(existing.Id, 300, Token).Returns(2);

        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.UpdateAsync(UpdateCommand(existing, capacity: 300), Token));

        exception.Field.ShouldBe("capacity");
        exception.Message.ShouldBe("2 event(s) at this venue offer more tickets than the new capacity.");
        existing.Capacity.ShouldBe(500);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Lowering_the_capacity_with_no_event_over_it_is_saved()
    {
        var existing = NewVenue(capacity: 500);
        ArrangeExisting(existing);
        Events.CountOverCapacityAsync(existing.Id, 300, Token).Returns(0);

        await Service.UpdateAsync(UpdateCommand(existing, capacity: 300), Token);

        existing.Capacity.ShouldBe(300);
        await Events.Received(1).CountOverCapacityAsync(existing.Id, 300, Token);
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(900)]
    public async Task Keeping_or_raising_the_capacity_counts_nothing(int capacity)
    {
        var existing = NewVenue(capacity: 500);
        ArrangeExisting(existing);

        await Service.UpdateAsync(UpdateCommand(existing, capacity: capacity), Token);

        await Events.DidNotReceiveWithAnyArgs().CountOverCapacityAsync(default, default, default);
    }

    [Fact]
    public async Task Update_with_an_unknown_time_zone_throws_a_time_zone_error()
    {
        var existing = NewVenue();
        ArrangeExisting(existing);
        var command = UpdateCommand(existing) with { TimeZone = "Mars/Base" };

        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.UpdateAsync(command, Token));

        exception.Field.ShouldBe("timeZone");
    }

    [Fact]
    public async Task Delete_locks_the_venue_exclusively_counts_current_events_then_removes_and_saves()
    {
        var existing = NewVenue();
        ArrangeExisting(existing);
        Events.CountAtVenueAsync(existing.Id, Token).Returns(0);

        await Service.DeleteAsync(existing.Id, Token);

        Received.InOrder(() =>
        {
            UnitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Token);
            Venues.LockAsync(existing.Id, true, Token);
            Events.CountAtVenueAsync(existing.Id, Token);
            Venues.Remove(existing);
            UnitOfWork.SaveChangesAsync(Token);
        });
    }

    [Fact]
    public async Task Deleting_a_venue_in_use_throws_conflict_with_the_count_and_keeps_it()
    {
        var existing = NewVenue();
        ArrangeExisting(existing);
        Events.CountAtVenueAsync(existing.Id, Token).Returns(2);

        var conflict = await Should.ThrowAsync<ConflictException>(() => Service.DeleteAsync(existing.Id, Token));

        conflict.Message.ShouldBe("The venue is used by 2 current event(s) and can't be deleted.");
        Venues.DidNotReceiveWithAnyArgs().Remove(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Delete_of_a_missing_venue_throws_not_found()
    {
        var id = Guid.CreateVersion7();
        Venues.LockAsync(id, true, Token).Returns(false);

        await Should.ThrowAsync<NotFoundException>(() => Service.DeleteAsync(id, Token));

        await Events.DidNotReceiveWithAnyArgs().CountAtVenueAsync(default, default);
        Venues.DidNotReceiveWithAnyArgs().Remove(default!);
    }
}
