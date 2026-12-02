using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Venues;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Persistence;

/// <summary>
/// Research R40, R41, FR-225: the transaction wrapper commits or rolls back everything (audit records included), and
/// unique and foreign key violations become conflicts with a specific detail, never a 500.
/// </summary>
public sealed class UnitOfWorkTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task A_completed_transaction_commits_the_change_and_its_audit_record()
    {
        await using var scope = TenantScope();
        var (db, unitOfWork) = Resolve(scope);
        var venue = NewVenue("Committed Hall");

        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                db.Add(venue);
                await unitOfWork.SaveChangesAsync(ct);
            },
            CancellationToken.None);

        (await TestData.ReadVenueAsync(Factory.ConnectionString, venue.Id)).ShouldNotBeNull();
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, venue.Id)).Select(r => r.Action).ShouldBe(["venue.created"]);
    }

    [Fact]
    public async Task The_generic_overload_returns_the_delegates_result_after_committing()
    {
        await using var scope = TenantScope();
        var (db, unitOfWork) = Resolve(scope);
        var venue = NewVenue("Returned Hall");

        var result = await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                db.Add(venue);
                await unitOfWork.SaveChangesAsync(ct);
                return venue.Id;
            },
            CancellationToken.None);

        result.ShouldBe(venue.Id);
        (await TestData.ReadVenueAsync(Factory.ConnectionString, venue.Id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task An_exception_rolls_back_the_saved_change_and_its_audit_record()
    {
        await using var scope = TenantScope();
        var (db, unitOfWork) = Resolve(scope);
        var venue = NewVenue("Rolled Back Hall");

        await Should.ThrowAsync<InvalidOperationException>(() => unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                db.Add(venue);
                await unitOfWork.SaveChangesAsync(ct);
                throw new InvalidOperationException("Something failed after the save.");
            },
            CancellationToken.None));

        (await TestData.CountRowsAsync(Factory.ConnectionString, "venues")).ShouldBe(0);
        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(0);
    }

    [Fact]
    public async Task A_nested_call_joins_the_outer_transaction()
    {
        await using var scope = TenantScope();
        var (db, unitOfWork) = Resolve(scope);
        var venue = NewVenue("Nested Hall");

        await Should.ThrowAsync<InvalidOperationException>(() => unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                await unitOfWork.ExecuteInTransactionAsync(
                    async inner =>
                    {
                        db.Add(venue);
                        await unitOfWork.SaveChangesAsync(inner);
                    },
                    ct);
                throw new InvalidOperationException("The outer work failed after the inner one completed.");
            },
            CancellationToken.None));

        (await TestData.CountRowsAsync(Factory.ConnectionString, "venues")).ShouldBe(0);
    }

    [Fact]
    public async Task A_row_lock_outside_a_transaction_is_refused()
    {
        await using var scope = TenantScope();
        var venues = scope.ServiceProvider.GetRequiredService<IVenueRepository>();

        await Should.ThrowAsync<InvalidOperationException>(() => venues.LockAsync(Guid.CreateVersion7(), exclusive: true, CancellationToken.None));
    }

    [Fact]
    public async Task A_duplicate_venue_name_hitting_the_unique_index_is_a_conflict_with_the_venue_detail()
    {
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Main Hall");
        await using var scope = TenantScope();
        var (db, unitOfWork) = Resolve(scope);
        db.Add(NewVenue(" main HALL "));

        var conflict = await Should.ThrowAsync<ConflictException>(() => unitOfWork.SaveChangesAsync(CancellationToken.None));

        conflict.Message.ShouldBe("A venue with this name already exists.");
        conflict.IsConcurrentChange.ShouldBeFalse();
    }

    [Fact]
    public async Task A_duplicate_ticket_type_name_hitting_the_unique_index_is_a_conflict_with_the_ticket_type_detail()
    {
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString);
        await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "VIP");
        await using var scope = TenantScope();
        var (db, unitOfWork) = Resolve(scope);

        // Loaded without its ticket types, so the aggregate can't see the clash and only the index catches it.
        var owner = await db.Set<Event>().FirstAsync(e => e.Id == eventId);
        owner.AddTicketType("vip", null, 30m, "EUR", 10, null, null, DateTimeOffset.UtcNow);

        var conflict = await Should.ThrowAsync<ConflictException>(() => unitOfWork.SaveChangesAsync(CancellationToken.None));

        conflict.Message.ShouldBe("This event already has a ticket type with this name.");
        (await TestData.ReadTicketsOfferedAsync(Factory.ConnectionString, eventId)).ShouldBe(100);
    }

    [Fact]
    public async Task A_foreign_key_violation_is_a_conflict_not_a_server_error()
    {
        await using var scope = TenantScope();
        var (db, unitOfWork) = Resolve(scope);
        var start = DateTimeOffset.UtcNow.AddDays(30);
        var created = Event.Create("Nowhere", null, start, start.AddHours(2), null, DateTimeOffset.UtcNow);
        db.Add(created);

        // Bypass the service's "venue not found" check to prove the database refuses an unknown venue too.
        db.Entry(created).Property(e => e.VenueId).CurrentValue = Guid.CreateVersion7();

        var conflict = await Should.ThrowAsync<ConflictException>(() => unitOfWork.SaveChangesAsync(CancellationToken.None));

        conflict.IsConcurrentChange.ShouldBeFalse();
        (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(0);
    }

    private AsyncServiceScope TenantScope()
    {
        var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(TestData.OrganizerA);
        return scope;
    }

    private static (TicketingDbContext Db, IUnitOfWork UnitOfWork) Resolve(AsyncServiceScope scope) =>
        (scope.ServiceProvider.GetRequiredService<TicketingDbContext>(), scope.ServiceProvider.GetRequiredService<IUnitOfWork>());

    private static Venue NewVenue(string name) =>
        Venue.Create(name, "Main St 1", null, "Berlin", null, null, "DE", "Europe/Berlin", 500);
}
