using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.CheckIns;

/// <summary>FR-512 to FR-515, FR-523, research R88, R89: history, attendance and lookup over a substituted repository.</summary>
public sealed class CheckInQueryServiceTests
{
    private const string Code = "01HZX3K9M2Q7V8W4R6T5Y0B1CD";

    private static readonly Guid EventId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);

    private readonly ICheckInRepository _checkIns = Substitute.For<ICheckInRepository>();

    public CheckInQueryServiceTests()
    {
        _checkIns.FindEventAsync(EventId, Arg.Any<CancellationToken>()).Returns(new CheckInEvent(EventId, "Spring Festival", Start, Start.AddHours(3), false));
    }

    private CheckInQueryService Service() => new(_checkIns);

    private static CheckInListItemResponse Row(int minutes) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "01HZ", "General admission", Start.AddMinutes(minutes), "North door", "dana", "Dana Door");

    private ListCheckInsCommand Command(int pageSize = 20, string? cursor = null, DateTimeOffset? from = null, DateTimeOffset? to = null, string? gate = null, string? staffId = null) =>
        new(EventId, cursor, pageSize, gate, staffId, from, to);

    [Fact]
    public async Task List_maps_rows_to_the_page_with_a_code_prefix_and_no_buyer()
    {
        var rows = new[] { Row(5), Row(4) };
        _checkIns.SearchAsync(Arg.Any<ListCheckInsQuery>(), Arg.Any<CancellationToken>()).Returns(rows);

        var page = await Service().ListAsync(Command(), TestContext.Current.CancellationToken);

        page.Items.ShouldBe(rows);
        page.PageSize.ShouldBe(20);
        page.HasMore.ShouldBeFalse();
        page.NextCursor.ShouldBeNull();
        typeof(CheckInListItemResponse).GetProperties().Select(p => p.Name).ShouldNotContain(n => n.Contains("Buyer", StringComparison.Ordinal) || n == "Code" || n == "TenantId");
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(-3, 20)]
    [InlineData(20, 20)]
    [InlineData(100, 100)]
    [InlineData(500, 100)]
    public async Task The_page_size_defaults_to_20_and_is_capped_at_100(int requested, int expected)
    {
        _checkIns.SearchAsync(Arg.Any<ListCheckInsQuery>(), Arg.Any<CancellationToken>()).Returns([]);

        var page = await Service().ListAsync(Command(requested), TestContext.Current.CancellationToken);

        page.PageSize.ShouldBe(expected);
        await _checkIns.Received(1).SearchAsync(Arg.Is<ListCheckInsQuery>(q => q.PageSize == expected), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_surplus_row_gives_a_next_cursor_that_decodes_to_the_last_row_kept()
    {
        var rows = Enumerable.Range(0, 4).Select(i => Row(10 - i)).ToList();
        _checkIns.SearchAsync(Arg.Any<ListCheckInsQuery>(), Arg.Any<CancellationToken>()).Returns(rows);

        var page = await Service().ListAsync(Command(3), TestContext.Current.CancellationToken);

        page.Items.Count.ShouldBe(3);
        page.HasMore.ShouldBeTrue();
        CursorCodec.TryDecode(page.NextCursor, out var at, out var id).ShouldBeTrue();
        at.ShouldBe(rows[2].CheckedInAt);
        id.ShouldBe(rows[2].Id);
    }

    [Fact]
    public async Task The_cursor_and_filters_reach_the_repository_decoded_and_trimmed()
    {
        var at = Start.AddMinutes(7);
        var id = Guid.CreateVersion7();
        _checkIns.SearchAsync(Arg.Any<ListCheckInsQuery>(), Arg.Any<CancellationToken>()).Returns([]);

        await Service().ListAsync(
            Command(cursor: CursorCodec.Encode(at, id), gate: " North door ", staffId: " dana ", from: Start, to: Start.AddHours(1)),
            TestContext.Current.CancellationToken);

        await _checkIns.Received(1).SearchAsync(
            Arg.Is<ListCheckInsQuery>(q => q.CursorAt == at && q.CursorId == id && q.Gate == "North door" && q.StaffId == "dana"
                && q.From == Start && q.To == Start.AddHours(1) && q.EventId == EventId),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_blank_gate_or_staff_filter_means_no_filter()
    {
        _checkIns.SearchAsync(Arg.Any<ListCheckInsQuery>(), Arg.Any<CancellationToken>()).Returns([]);

        await Service().ListAsync(Command(gate: "  ", staffId: ""), TestContext.Current.CancellationToken);

        await _checkIns.Received(1).SearchAsync(Arg.Is<ListCheckInsQuery>(q => q.Gate == null && q.StaffId == null), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task From_after_to_is_a_validation_error_on_from()
    {
        var thrown = await Should.ThrowAsync<DomainValidationException>(
            () => Service().ListAsync(Command(from: Start.AddHours(2), to: Start), TestContext.Current.CancellationToken));

        thrown.Field.ShouldBe("from");
    }

    [Fact]
    public async Task A_malformed_cursor_is_a_validation_error_on_cursor_and_runs_no_query()
    {
        var thrown = await Should.ThrowAsync<DomainValidationException>(
            () => Service().ListAsync(Command(cursor: "garbage!"), TestContext.Current.CancellationToken));

        thrown.Field.ShouldBe("cursor");
        await _checkIns.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);
    }

    [Fact]
    public async Task An_unknown_or_deleted_event_is_not_found_for_every_read()
    {
        var unknown = Guid.CreateVersion7();
        var deleted = Guid.CreateVersion7();
        _checkIns.FindEventAsync(unknown, Arg.Any<CancellationToken>()).Returns((CheckInEvent?)null);
        _checkIns.FindEventAsync(deleted, Arg.Any<CancellationToken>()).Returns(new CheckInEvent(deleted, "Gone", Start, Start.AddHours(1), true));
        _checkIns.LookupAsync(Code, Arg.Any<CancellationToken>()).Returns(
            new TicketLookupRow(Guid.CreateVersion7(), EventId, "Spring Festival", TicketStatus.Valid, "General admission", null, null, null));

        foreach (var id in new[] { unknown, deleted })
        {
            await Should.ThrowAsync<NotFoundException>(() => Service().ListAsync(Command() with { EventId = id }, TestContext.Current.CancellationToken));
            await Should.ThrowAsync<NotFoundException>(() => Service().GetAttendanceAsync(id, TestContext.Current.CancellationToken));
            await Should.ThrowAsync<NotFoundException>(() => Service().LookupAsync(id, Code, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Attendance_totals_are_the_sum_of_the_groups_and_issued_is_checked_in_plus_not_yet()
    {
        var general = Guid.CreateVersion7();
        var vip = Guid.CreateVersion7();
        _checkIns.GetAttendanceAsync(EventId, Arg.Any<CancellationToken>()).Returns(
        [
            new AttendanceRow(general, "General admission", 100, 40, 60),
            new AttendanceRow(vip, "VIP", 20, 5, 15),
            new AttendanceRow(null, "Early bird", 3, 3, 0),
            new AttendanceRow(Guid.CreateVersion7(), "Unsold", 0, 0, 0),
        ]);

        var summary = await Service().GetAttendanceAsync(EventId, TestContext.Current.CancellationToken);

        summary.EventId.ShouldBe(EventId);
        summary.Issued.ShouldBe(123);
        summary.CheckedIn.ShouldBe(48);
        summary.NotYet.ShouldBe(75);
        summary.Issued.ShouldBe(summary.CheckedIn + summary.NotYet);
        summary.TicketTypes.Count.ShouldBe(4);
        summary.TicketTypes.ShouldAllBe(t => t.Issued == t.CheckedIn + t.NotYet);
        summary.TicketTypes[2].TicketTypeId.ShouldBeNull();
        summary.TicketTypes[2].TicketTypeName.ShouldBe("Early bird");
    }

    [Fact]
    public async Task An_event_with_no_ticket_types_has_an_empty_summary_of_zeros()
    {
        _checkIns.GetAttendanceAsync(EventId, Arg.Any<CancellationToken>()).Returns([]);

        var summary = await Service().GetAttendanceAsync(EventId, TestContext.Current.CancellationToken);

        (summary.Issued, summary.CheckedIn, summary.NotYet).ShouldBe((0, 0, 0));
        summary.TicketTypes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(TicketStatus.Valid, false, "valid")]
    [InlineData(TicketStatus.Void, false, "void")]
    [InlineData(TicketStatus.Valid, true, "checkedIn")]
    [InlineData(TicketStatus.Void, true, "checkedIn")]
    public async Task Lookup_reports_valid_void_or_checked_in_and_checked_in_wins_over_void(TicketStatus stored, bool checkedIn, string expected)
    {
        var at = Start.AddMinutes(12);
        _checkIns.LookupAsync(Code, Arg.Any<CancellationToken>()).Returns(
            new TicketLookupRow(
                Guid.CreateVersion7(), EventId, "Spring Festival", stored, "General admission",
                checkedIn ? at : null, checkedIn ? "North door" : null, checkedIn ? "Dana Door" : null));

        var response = await Service().LookupAsync(EventId, Code, TestContext.Current.CancellationToken);

        response.Status.ShouldBe(expected);
        response.EventId.ShouldBe(EventId);
        response.EventTitle.ShouldBe("Spring Festival");
        response.TicketTypeName.ShouldBe("General admission");
        if (checkedIn)
        {
            response.CheckIn.ShouldNotBeNull().ShouldBe(new TicketLookupCheckInResponse(at, "North door", "Dana Door"));
        }
        else
        {
            response.CheckIn.ShouldBeNull();
        }
    }

    [Fact]
    public async Task Lookup_names_the_tickets_own_event_even_when_it_differs_from_the_route()
    {
        var other = Guid.CreateVersion7();
        _checkIns.LookupAsync(Code, Arg.Any<CancellationToken>()).Returns(
            new TicketLookupRow(Guid.CreateVersion7(), other, "Autumn Gala", TicketStatus.Valid, "VIP", null, null, null));

        var response = await Service().LookupAsync(EventId, Code, TestContext.Current.CancellationToken);

        response.EventId.ShouldBe(other);
        response.EventTitle.ShouldBe("Autumn Gala");
    }

    [Fact]
    public async Task Lookup_of_a_malformed_or_unknown_code_is_the_same_refusal_and_a_malformed_one_runs_no_query()
    {
        _checkIns.LookupAsync(Code, Arg.Any<CancellationToken>()).Returns((TicketLookupRow?)null);

        var unknown = await Should.ThrowAsync<CheckInRefusedException>(() => Service().LookupAsync(EventId, Code, TestContext.Current.CancellationToken));
        var malformed = await Should.ThrowAsync<CheckInRefusedException>(() => Service().LookupAsync(EventId, "nope", TestContext.Current.CancellationToken));

        unknown.Reason.ShouldBe(CheckInRefusalReason.CodeNotRecognized);
        malformed.Reason.ShouldBe(CheckInRefusalReason.CodeNotRecognized);
        await _checkIns.Received(1).LookupAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void The_lookup_response_has_no_buyer_order_or_code()
    {
        var names = typeof(TicketLookupResponse).GetProperties().Select(p => p.Name).Concat(typeof(TicketLookupCheckInResponse).GetProperties().Select(p => p.Name)).ToList();

        names.ShouldNotContain(n => n.Contains("Buyer", StringComparison.Ordinal) || n.Contains("Order", StringComparison.Ordinal) || n == "Code" || n == "TicketCode");
    }
}
