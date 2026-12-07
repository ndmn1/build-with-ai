using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.DomainEvents;

namespace Acme.Ticketing.UnitTests.Domain.DomainEvents;

/// <summary>Research R113: the admit factory raises one <c>checkin.admitted</c>; a refused scan creates nothing.</summary>
public sealed class CheckInDomainEventsTests
{
    private static readonly Guid EventId = Guid.CreateVersion7();
    private static readonly Guid TicketId = Guid.CreateVersion7();
    private static readonly Guid TypeId = Guid.CreateVersion7();
    private static readonly DateTimeOffset At = new(2026, 12, 5, 18, 2, 11, 123, TimeSpan.FromHours(2));

    [Fact]
    public void Record_raises_one_checkin_admitted_with_event_ticket_and_ticket_type()
    {
        var checkIn = CheckIn.Record(EventId, TicketId, TypeId, "General", At, "North", "dana", "Dana Door");

        var raised = ((IRaisesDomainEvents)checkIn).PendingDomainEvents.ShouldHaveSingleItem();

        var admitted = raised.ShouldBeOfType<CheckInAdmitted>();
        admitted.Type.ShouldBe("checkin.admitted");
        admitted.EventId.ShouldBe(EventId);
        admitted.TicketId.ShouldBe(TicketId);
        admitted.TicketTypeId.ShouldBe(TypeId);
        admitted.OccurredAt.ShouldBe(Entity.UtcMicroseconds(At));
    }

    [Fact]
    public void A_refused_record_creates_nothing()
    {
        Should.Throw<DomainValidationException>(() =>
            CheckIn.Record(EventId, TicketId, TypeId, "General", At, new string('g', CheckIn.GateMaxLength + 1), "dana", null));
        Should.Throw<ArgumentException>(() => CheckIn.Record(Guid.Empty, TicketId, TypeId, "General", At, null, "dana", null));
    }

    [Fact]
    public void Clearing_empties_the_list_and_leaves_the_audit_entry()
    {
        var checkIn = CheckIn.Record(EventId, TicketId, TypeId, "General", At, null, "dana", null);

        ((IRaisesDomainEvents)checkIn).ClearPendingDomainEvents();

        ((IRaisesDomainEvents)checkIn).PendingDomainEvents.ShouldBeEmpty();
        ((IRecordsAuditEvents)checkIn).PendingAuditEntries.ShouldHaveSingleItem().Action.ShouldBe("check-in.admitted");
    }
}
