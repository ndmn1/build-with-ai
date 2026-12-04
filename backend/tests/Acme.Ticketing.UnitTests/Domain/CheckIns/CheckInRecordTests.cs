using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.UnitTests.Domain.CheckIns;

/// <summary>data-model.md "CheckIn", FR-505, FR-506, FR-519, research R91: the one way a check-in comes to exist.</summary>
public sealed class CheckInRecordTests
{
    private static readonly Guid EventId = Guid.CreateVersion7();
    private static readonly Guid TicketId = Guid.CreateVersion7();
    private static readonly Guid TypeId = Guid.CreateVersion7();
    private static readonly DateTimeOffset At = new(2026, 12, 5, 18, 2, 11, 123, TimeSpan.FromHours(2));

    private static CheckIn Record(string? gate = "North door", string staffId = "dana", string? staffName = "Dana Door", Guid? eventId = null, Guid? ticketId = null) =>
        CheckIn.Record(eventId ?? EventId, ticketId ?? TicketId, TypeId, "General admission", At, gate, staffId, staffName);

    [Fact]
    public void Record_sets_the_event_ticket_type_time_gate_and_staff()
    {
        var checkIn = Record();

        checkIn.EventId.ShouldBe(EventId);
        checkIn.TicketId.ShouldBe(TicketId);
        checkIn.TicketTypeId.ShouldBe(TypeId);
        checkIn.TicketTypeName.ShouldBe("General admission");
        checkIn.CheckedInAt.ShouldBe(Entity.UtcMicroseconds(At));
        checkIn.CheckedInAt.Offset.ShouldBe(TimeSpan.Zero);
        checkIn.Gate.ShouldBe("North door");
        checkIn.StaffId.ShouldBe("dana");
        checkIn.StaffName.ShouldBe("Dana Door");
        checkIn.Id.ShouldNotBe(Guid.Empty);
    }

    [Theory]
    [InlineData("  North door  ", "North door")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void The_gate_is_trimmed_and_a_blank_one_is_stored_as_none(string? gate, string? expected)
    {
        Record(gate: gate).Gate.ShouldBe(expected);
    }

    [Fact]
    public void A_gate_of_100_characters_after_trimming_is_accepted_and_one_of_101_is_refused()
    {
        Record(gate: " " + new string('g', CheckIn.GateMaxLength) + " ").Gate.ShouldBe(new string('g', CheckIn.GateMaxLength));

        var thrown = Should.Throw<DomainValidationException>(() => Record(gate: new string('g', CheckIn.GateMaxLength + 1)));
        thrown.Field.ShouldBe("gate");
        thrown.Message.ShouldBe(CheckIn.GateTooLongMessage);
    }

    [Fact]
    public void An_empty_id_is_refused()
    {
        Should.Throw<ArgumentException>(() => Record(eventId: Guid.Empty));
        Should.Throw<ArgumentException>(() => Record(ticketId: Guid.Empty));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_staff_id_is_refused(string staffId)
    {
        Should.Throw<ArgumentException>(() => Record(staffId: staffId));
        Should.Throw<ArgumentNullException>(() => Record(staffId: null!));
    }

    [Fact]
    public void The_staff_name_is_trimmed_and_cut_to_its_limit_and_a_blank_one_is_none()
    {
        Record(staffName: "  Dana  ").StaffName.ShouldBe("Dana");
        Record(staffName: new string('n', CheckIn.StaffNameMaxLength + 50)).StaffName.ShouldBe(new string('n', CheckIn.StaffNameMaxLength));
        Record(staffName: "  ").StaffName.ShouldBeNull();
        Record(staffName: null).StaffName.ShouldBeNull();
    }

    [Fact]
    public void Record_queues_exactly_one_audit_entry_with_the_ticket_event_and_gate_and_never_a_code()
    {
        var source = (IRecordsAuditEvents)Record();

        source.AuditItemType.ShouldBe("check-in");
        var entry = source.PendingAuditEntries.ShouldHaveSingleItem();
        entry.Action.ShouldBe("check-in.admitted");
        entry.BySystem.ShouldBeFalse();
        entry.Changes.Select(c => (c.Field, c.OldValue, c.NewValue)).ShouldBe(
            [
                ("ticketId", null, TicketId.ToString()),
                ("eventId", null, EventId.ToString()),
                ("gate", null, "North door"),
            ]);
    }

    [Fact]
    public void The_audit_entry_leaves_the_gate_out_when_there_is_none()
    {
        var entry = ((IRecordsAuditEvents)Record(gate: " ")).PendingAuditEntries.ShouldHaveSingleItem();

        entry.Changes.Select(c => c.Field).ShouldBe(["ticketId", "eventId"]);
    }

    [Fact]
    public void Clearing_the_pending_entries_empties_them()
    {
        var source = (IRecordsAuditEvents)Record();

        source.ClearPendingAuditEntries();

        source.PendingAuditEntries.ShouldBeEmpty();
    }

    [Fact]
    public void A_check_in_has_no_public_method_that_edits_it()
    {
        var methods = typeof(CheckIn)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .ToList();
        var setters = typeof(CheckIn)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(p => p.SetMethod is { IsPublic: true });

        methods.ShouldBeEmpty();
        setters.ShouldBeEmpty();
    }
}
