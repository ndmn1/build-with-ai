using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Orders;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.CheckIns;

/// <summary>
/// FR-502 to FR-506, research R83, R85, R86, R91: the one ordered method that admits or refuses a scan, with stores replaced by
/// NSubstitute and a clock that can be moved in both directions.
/// </summary>
public sealed class CheckInServiceTests
{
    private const string Code = "01HZX3K9M2Q7V8W4R6T5Y0B1CD";

    private static readonly Guid EventId = Guid.CreateVersion7();
    private static readonly Guid OtherEventId = Guid.CreateVersion7();
    private static readonly Guid TicketId = Guid.CreateVersion7();
    private static readonly Guid TypeId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddHours(3);

    private readonly ICheckInRepository _checkIns = Substitute.For<ICheckInRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly ICurrentUser _user = Substitute.For<ICurrentUser>();
    private readonly ICheckInEvents _events = Substitute.For<ICheckInEvents>();
    private readonly SettableClock _clock = new(Start.AddMinutes(30));
    private readonly CheckInOptions _options = new();

    public CheckInServiceTests()
    {
        _user.UserId.Returns("dana");
        _user.DisplayName.Returns("Dana Door");
        _unitOfWork
            .ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task<CheckInResponse>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<CancellationToken, Task<CheckInResponse>>>()(call.Arg<CancellationToken>()));
        Arrange();
    }

    private CheckInService Service() =>
        new(_checkIns, _unitOfWork, _user, Options.Create(_options), _events, new CheckInTelemetry(), _clock);

    /// <summary>Arranges a ticket and an event where every rule passes, then breaks the ones asked for.</summary>
    private void Arrange(
        bool unknownCode = false,
        bool closed = false,
        bool otherEvent = false,
        bool alreadyCheckedIn = false,
        bool isVoid = false,
        bool deleted = false)
    {
        if (closed)
        {
            _clock.SetUtcNow(End.AddHours(10));
        }

        _checkIns.FindTicketByCodeAsync(Code, Arg.Any<CancellationToken>()).Returns(
            unknownCode ? null : new TicketForCheckIn(TicketId, otherEvent ? OtherEventId : EventId, TicketStatus.Valid, TypeId, "General admission"));
        _checkIns.FindEventAsync(EventId, Arg.Any<CancellationToken>()).Returns(new CheckInEvent(EventId, "Spring Festival", Start, End, deleted));
        _checkIns.FindEventAsync(OtherEventId, Arg.Any<CancellationToken>()).Returns(new CheckInEvent(OtherEventId, "Autumn Gala", Start, End, false));
        _checkIns.LockTicketAsync(TicketId, Arg.Any<CancellationToken>()).Returns(true);
        _checkIns.FindForTicketAsync(TicketId, Arg.Any<CancellationToken>()).Returns(
            alreadyCheckedIn ? CheckIn.Record(EventId, TicketId, TypeId, "General admission", Start.AddMinutes(10), "South door", "ann", "Ann Door") : null);
        _checkIns.GetTicketStatusAsync(TicketId, Arg.Any<CancellationToken>()).Returns(isVoid ? TicketStatus.Void : TicketStatus.Valid);
    }

    [Fact]
    public async Task Admit_records_one_check_in_with_the_staff_from_the_token_and_the_clocks_time()
    {
        CheckIn? added = null;
        _checkIns.When(r => r.Add(Arg.Any<CheckIn>())).Do(call => added = call.Arg<CheckIn>());

        var response = await Service().AdmitAsync(EventId, Code, " North door ", TestContext.Current.CancellationToken);

        added.ShouldNotBeNull();
        added.EventId.ShouldBe(EventId);
        added.TicketId.ShouldBe(TicketId);
        added.TicketTypeId.ShouldBe(TypeId);
        added.TicketTypeName.ShouldBe("General admission");
        added.StaffId.ShouldBe("dana");
        added.StaffName.ShouldBe("Dana Door");
        added.Gate.ShouldBe("North door");
        added.CheckedInAt.ShouldBe(Start.AddMinutes(30));
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        response.Id.ShouldBe(added.Id);
        response.EventId.ShouldBe(EventId);
        response.EventTitle.ShouldBe("Spring Festival");
        response.TicketId.ShouldBe(TicketId);
        response.TicketTypeName.ShouldBe("General admission");
        response.CheckedInAt.ShouldBe(Start.AddMinutes(30));
        response.Gate.ShouldBe("North door");
        response.StaffName.ShouldBe("Dana Door");
    }

    [Fact]
    public async Task Admit_normalizes_the_code_before_the_lookup()
    {
        await Service().AdmitAsync(EventId, "  " + Code.ToLowerInvariant() + " ", null, TestContext.Current.CancellationToken);

        await _checkIns.Received(1).FindTicketByCodeAsync(Code, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// FR-502: the first reason of this order wins, for every combination of the five (the 32 bit patterns cover each pair and
    /// all five at once): code not recognized, event not open, different event, already checked in, void.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllCombinations))]
    public async Task The_first_applicable_refusal_of_fr_502_wins(int flags)
    {
        Arrange(
            unknownCode: (flags & 1) != 0,
            closed: (flags & 2) != 0,
            otherEvent: (flags & 4) != 0,
            alreadyCheckedIn: (flags & 8) != 0,
            isVoid: (flags & 16) != 0);
        CheckInRefusalReason? expected = null;
        foreach (var (bit, reason) in new[]
        {
            (1, CheckInRefusalReason.CodeNotRecognized),
            (2, CheckInRefusalReason.NotOpen),
            (4, CheckInRefusalReason.WrongEvent),
            (8, CheckInRefusalReason.AlreadyCheckedIn),
            (16, CheckInRefusalReason.TicketVoid),
        })
        {
            if ((flags & bit) != 0)
            {
                expected = reason;
                break;
            }
        }

        var attempt = () => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken);

        if (expected is null)
        {
            (await attempt()).TicketId.ShouldBe(TicketId);
            _checkIns.Received(1).Add(Arg.Any<CheckIn>());
            return;
        }

        var refused = await Should.ThrowAsync<CheckInRefusedException>(attempt);
        refused.Reason.ShouldBe(expected.Value);
        _checkIns.DidNotReceive().Add(Arg.Any<CheckIn>());
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    public static TheoryData<int> AllCombinations() => [.. Enumerable.Range(0, 32)];

    [Fact]
    public async Task A_malformed_code_is_refused_before_any_repository_call()
    {
        foreach (var bad in new[] { null, "", "  ", "short", new string('A', 10_000), "0123456789-123456789-1234" })
        {
            var refused = await Should.ThrowAsync<CheckInRefusedException>(
                () => Service().AdmitAsync(EventId, bad, null, TestContext.Current.CancellationToken));

            refused.Reason.ShouldBe(CheckInRefusalReason.CodeNotRecognized);
        }

        _checkIns.ReceivedCalls().ShouldBeEmpty();
        _unitOfWork.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unknown_event_is_not_found_and_not_a_refusal()
    {
        var unknown = Guid.CreateVersion7();
        _checkIns.FindEventAsync(unknown, Arg.Any<CancellationToken>()).Returns((CheckInEvent?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service().AdmitAsync(unknown, Code, null, TestContext.Current.CancellationToken));

        _events.DidNotReceiveWithAnyArgs().Refused(default, default, default!);
    }

    [Fact]
    public async Task A_bad_code_for_an_unknown_event_is_still_code_not_recognized()
    {
        var unknown = Guid.CreateVersion7();
        Arrange(unknownCode: true);
        _checkIns.FindEventAsync(unknown, Arg.Any<CancellationToken>()).Returns((CheckInEvent?)null);

        var refused = await Should.ThrowAsync<CheckInRefusedException>(
            () => Service().AdmitAsync(unknown, Code, null, TestContext.Current.CancellationToken));

        refused.Reason.ShouldBe(CheckInRefusalReason.CodeNotRecognized);
    }

    [Fact]
    public async Task A_deleted_event_is_not_open_with_event_deleted_and_no_period()
    {
        Arrange(deleted: true);

        var refused = await Should.ThrowAsync<CheckInRefusedException>(
            () => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));

        refused.Reason.ShouldBe(CheckInRefusalReason.NotOpen);
        refused.EventDeleted.ShouldBeTrue();
        refused.OpensAt.ShouldBeNull();
        refused.ClosesAt.ShouldBeNull();
    }

    [Fact]
    public async Task The_period_edges_are_inclusive_and_one_tick_outside_refuses()
    {
        _options.OpenBeforeStartMinutes = 60;
        _options.CloseAfterEndMinutes = 30;
        var opens = Start.AddMinutes(-60);
        var closes = End.AddMinutes(30);

        _clock.SetUtcNow(opens);
        (await Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken)).ShouldNotBeNull();

        _clock.SetUtcNow(closes);
        (await Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken)).ShouldNotBeNull();

        foreach (var outside in new[] { opens.AddTicks(-1), closes.AddTicks(1) })
        {
            _clock.SetUtcNow(outside);
            var refused = await Should.ThrowAsync<CheckInRefusedException>(
                () => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));

            refused.Reason.ShouldBe(CheckInRefusalReason.NotOpen);
            refused.OpensAt.ShouldBe(opens);
            refused.ClosesAt.ShouldBe(closes);
            refused.EventDeleted.ShouldBeFalse();
        }
    }

    [Fact]
    public async Task A_zero_minute_setting_opens_exactly_at_the_start_and_closes_exactly_at_the_end()
    {
        _options.OpenBeforeStartMinutes = 0;
        _options.CloseAfterEndMinutes = 0;

        _clock.SetUtcNow(Start.AddTicks(-1));
        await Should.ThrowAsync<CheckInRefusedException>(() => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));
        _clock.SetUtcNow(Start);
        (await Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken)).ShouldNotBeNull();
        _clock.SetUtcNow(End);
        (await Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken)).ShouldNotBeNull();
        _clock.SetUtcNow(End.AddTicks(1));
        await Should.ThrowAsync<CheckInRefusedException>(() => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_ticket_for_a_different_event_names_that_event()
    {
        Arrange(otherEvent: true);

        var refused = await Should.ThrowAsync<CheckInRefusedException>(
            () => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));

        refused.Reason.ShouldBe(CheckInRefusalReason.WrongEvent);
        refused.TicketEventId.ShouldBe(OtherEventId);
        refused.TicketEventTitle.ShouldBe("Autumn Gala");
        await _checkIns.DidNotReceiveWithAnyArgs().LockTicketAsync(default, default);
    }

    [Fact]
    public async Task An_already_checked_in_ticket_carries_the_first_check_ins_time_gate_and_staff_name()
    {
        Arrange(alreadyCheckedIn: true);

        var refused = await Should.ThrowAsync<CheckInRefusedException>(
            () => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));

        refused.Reason.ShouldBe(CheckInRefusalReason.AlreadyCheckedIn);
        refused.CheckedInAt.ShouldBe(Start.AddMinutes(10));
        refused.Gate.ShouldBe("South door");
        refused.StaffName.ShouldBe("Ann Door");
    }

    [Fact]
    public async Task A_checked_in_ticket_that_is_also_void_gives_already_checked_in()
    {
        Arrange(alreadyCheckedIn: true, isVoid: true);

        var refused = await Should.ThrowAsync<CheckInRefusedException>(
            () => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));

        refused.Reason.ShouldBe(CheckInRefusalReason.AlreadyCheckedIn);
    }

    [Fact]
    public async Task A_refund_that_commits_before_the_lock_is_seen_because_the_status_is_read_after_it()
    {
        // The first read saw a valid ticket; by the time the lock is held, the refund has voided it.
        _checkIns.GetTicketStatusAsync(TicketId, Arg.Any<CancellationToken>()).Returns(TicketStatus.Void);

        var refused = await Should.ThrowAsync<CheckInRefusedException>(
            () => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));

        refused.Reason.ShouldBe(CheckInRefusalReason.TicketVoid);
        Received.InOrder(async () =>
        {
            await _checkIns.LockTicketAsync(TicketId, Arg.Any<CancellationToken>());
            await _checkIns.FindForTicketAsync(TicketId, Arg.Any<CancellationToken>());
            await _checkIns.GetTicketStatusAsync(TicketId, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task A_ticket_that_vanished_before_the_lock_is_not_recognized()
    {
        _checkIns.LockTicketAsync(TicketId, Arg.Any<CancellationToken>()).Returns(false);

        var refused = await Should.ThrowAsync<CheckInRefusedException>(
            () => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));

        refused.Reason.ShouldBe(CheckInRefusalReason.CodeNotRecognized);
        _checkIns.DidNotReceive().Add(Arg.Any<CheckIn>());
    }

    [Fact]
    public async Task A_refusal_logs_the_reason_event_and_masked_prefix_and_never_the_full_code()
    {
        Arrange(isVoid: true);

        await Should.ThrowAsync<CheckInRefusedException>(() => Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken));

        _events.Received(1).Refused(CheckInRefusalReason.TicketVoid, EventId, "01HZ…");
        foreach (var call in _events.ReceivedCalls())
        {
            call.GetArguments().Select(a => a?.ToString()).ShouldNotContain(a => a != null && a.Contains(Code, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_refusal_for_a_malformed_code_logs_only_the_masked_prefix()
    {
        await Should.ThrowAsync<CheckInRefusedException>(() => Service().AdmitAsync(EventId, "abcdefghij", null, TestContext.Current.CancellationToken));

        _events.Received(1).Refused(CheckInRefusalReason.CodeNotRecognized, EventId, "abcd…");
    }

    [Fact]
    public async Task An_admitted_scan_logs_no_refusal()
    {
        await Service().AdmitAsync(EventId, Code, null, TestContext.Current.CancellationToken);

        _events.DidNotReceiveWithAnyArgs().Refused(default, default, default!);
    }

    [Fact]
    public async Task A_gate_over_100_characters_is_a_validation_error_and_records_nothing()
    {
        await Should.ThrowAsync<Acme.Ticketing.Domain.Common.DomainValidationException>(
            () => Service().AdmitAsync(EventId, Code, new string('g', 101), TestContext.Current.CancellationToken));

        _checkIns.DidNotReceive().Add(Arg.Any<CheckIn>());
    }

    [Fact]
    public async Task The_request_token_is_forwarded_to_the_transaction_and_every_store_call()
    {
        using var source = new CancellationTokenSource();

        await Service().AdmitAsync(EventId, Code, null, source.Token);

        await _checkIns.Received().FindTicketByCodeAsync(Code, source.Token);
        await _checkIns.Received().LockTicketAsync(TicketId, source.Token);
        await _unitOfWork.Received(1).SaveChangesAsync(source.Token);
    }

    /// <summary>A clock a test can set to any instant, backwards too (a FakeTimeProvider only moves forward).</summary>
    private sealed class SettableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void SetUtcNow(DateTimeOffset value) => _now = value;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
