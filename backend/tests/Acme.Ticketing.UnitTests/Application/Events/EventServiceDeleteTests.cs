using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Events;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Acme.Ticketing.UnitTests.Application.Events;

/// <summary>
/// Feature 001 delete semantics, now inside one transaction under the event's <c>FOR UPDATE</c> lock with the feature 004
/// refusal when paid orders or payments in flight exist (research R62).
/// </summary>
public sealed class EventServiceDeleteTests : EventServiceTestBase
{
    [Fact]
    public async Task Delete_of_a_missing_event_throws_not_found_and_does_not_save()
    {
        var id = Guid.CreateVersion7();
        Repository.LockAsync(id, false, Token).Returns((EventLock?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.DeleteAsync(id, Token));

        await Orders.DidNotReceiveWithAnyArgs().CountBlockingEventDeleteAsync(default, default);
        Repository.DidNotReceiveWithAnyArgs().Remove(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Delete_locks_the_event_for_update_counts_blocking_orders_then_removes_and_saves_once_in_one_transaction()
    {
        var existing = NewEvent();
        ArrangeLock(existing.Id);
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);

        await Service.DeleteAsync(existing.Id, Token);

        Received.InOrder(() =>
        {
            UnitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Token);
            Repository.LockAsync(existing.Id, false, Token);
            Orders.CountBlockingEventDeleteAsync(existing.Id, Token);
            Repository.Remove(existing);
            UnitOfWork.SaveChangesAsync(Token);
        });
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
    }

    [Fact]
    public async Task An_event_with_paid_orders_or_payments_in_flight_is_refused_with_a_conflict()
    {
        var existing = NewEvent();
        ArrangeLock(existing.Id);
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);
        Orders.CountBlockingEventDeleteAsync(existing.Id, Token).Returns(1);

        var conflict = await Should.ThrowAsync<ConflictException>(() => Service.DeleteAsync(existing.Id, Token));

        conflict.Message.ShouldBe("The event has sold tickets and can't be deleted.");
        conflict.IsConcurrentChange.ShouldBeFalse();
        Repository.DidNotReceiveWithAnyArgs().Remove(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_delete_that_loses_a_race_discards_the_change_reloads_and_saves_again()
    {
        var stale = NewEvent();
        var current = NewEvent();
        ArrangeLock(stale.Id);
        Repository.GetByIdAsync(stale.Id, Token).Returns(stale, current);
        UnitOfWork.SaveChangesAsync(Token).Returns(
            _ => Task.FromException<int>(ConflictException.ConcurrentChange("event")),
            _ => Task.FromResult(1));

        await Service.DeleteAsync(stale.Id, Token);

        Received.InOrder(() =>
        {
            Repository.LockAsync(stale.Id, false, Token);
            Repository.Remove(stale);
            UnitOfWork.SaveChangesAsync(Token);
            UnitOfWork.DiscardChanges();
            Repository.LockAsync(stale.Id, false, Token);
            Repository.Remove(current);
            UnitOfWork.SaveChangesAsync(Token);
        });
        await UnitOfWork.Received(2).SaveChangesAsync(Token);
    }

    [Fact]
    public async Task A_delete_that_loses_to_another_delete_throws_not_found()
    {
        var existing = NewEvent();
        Repository.LockAsync(existing.Id, false, Token).Returns(new EventLock(null), (EventLock?)null);
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);
        UnitOfWork.SaveChangesAsync(Token).ThrowsAsync(ConflictException.ConcurrentChange("event"));

        await Should.ThrowAsync<NotFoundException>(() => Service.DeleteAsync(existing.Id, Token));

        UnitOfWork.Received(1).DiscardChanges();
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
    }

    [Fact]
    public async Task A_conflict_that_is_not_a_concurrent_change_is_not_retried()
    {
        var existing = NewEvent();
        ArrangeLock(existing.Id);
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);
        UnitOfWork.SaveChangesAsync(Token).ThrowsAsync(new ConflictException("The change breaks a data rule enforced by the database."));

        await Should.ThrowAsync<ConflictException>(() => Service.DeleteAsync(existing.Id, Token));

        UnitOfWork.DidNotReceive().DiscardChanges();
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
    }

    [Fact]
    public async Task A_delete_stops_retrying_after_the_attempt_limit()
    {
        var existing = NewEvent();
        ArrangeLock(existing.Id);
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);
        UnitOfWork.SaveChangesAsync(Token).ThrowsAsync(ConflictException.ConcurrentChange("event"));

        var conflict = await Should.ThrowAsync<ConflictException>(() => Service.DeleteAsync(existing.Id, Token));

        conflict.IsConcurrentChange.ShouldBeTrue();
        await UnitOfWork.Received(EventService.MaxDeleteAttempts).SaveChangesAsync(Token);
        UnitOfWork.Received(EventService.MaxDeleteAttempts - 1).DiscardChanges();
    }

    private void ArrangeLock(Guid id) => Repository.LockAsync(id, false, Token).Returns(new EventLock(null));
}
