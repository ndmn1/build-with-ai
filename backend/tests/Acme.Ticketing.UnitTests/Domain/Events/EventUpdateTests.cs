using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;

namespace Acme.Ticketing.UnitTests.Domain.Events;

/// <summary>data-model.md "Domain behaviour → Update".</summary>
public sealed class EventUpdateTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset OriginalStart = CreatedAt.AddDays(10);

    /// <summary>"Now" is after the original start, so the stored start is in the past.</summary>
    private static readonly DateTimeOffset Now = OriginalStart.AddDays(5);

    [Fact]
    public void Update_replaces_every_editable_field()
    {
        var updated = NewEvent();
        var start = Now.AddDays(3);

        updated.Update("  New title ", "New description", start, start.AddHours(2), null, Now);

        updated.Title.ShouldBe("New title");
        updated.Description.ShouldBe("New description");
        updated.StartsAt.ShouldBe(start);
        updated.EndsAt.ShouldBe(start.AddHours(2));
    }

    [Fact]
    public void Keeping_the_stored_start_is_allowed_even_when_it_is_in_the_past()
    {
        var updated = NewEvent();

        updated.Update("Renamed", null, OriginalStart, OriginalStart.AddHours(5), null, Now);

        updated.StartsAt.ShouldBe(OriginalStart);
        updated.Title.ShouldBe("Renamed");
        updated.Description.ShouldBeNull();
    }

    [Fact]
    public void Keeping_the_stored_start_given_in_another_offset_is_allowed()
    {
        var updated = NewEvent();

        updated.Update("Renamed", null, OriginalStart.ToOffset(TimeSpan.FromHours(-5)), OriginalStart.AddHours(5), null, Now);

        updated.StartsAt.ShouldBe(OriginalStart);
    }

    [Fact]
    public void Moving_the_start_to_a_different_past_time_is_rejected()
    {
        ShouldFail(e => e.Update("Title", null, OriginalStart.AddMinutes(1), OriginalStart.AddHours(5), null, Now), "startsAt");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Title_is_required(string? title)
    {
        ShouldFail(e => e.Update(title!, null, Now.AddDays(1), Now.AddDays(2), null, Now), "title");
    }

    [Fact]
    public void Title_over_200_characters_is_rejected()
    {
        ShouldFail(e => e.Update(new string('a', 201), null, Now.AddDays(1), Now.AddDays(2), null, Now), "title");
    }

    [Fact]
    public void Description_over_4000_characters_is_rejected()
    {
        ShouldFail(e => e.Update("Title", new string('d', 4001), Now.AddDays(1), Now.AddDays(2), null, Now), "description");
    }

    [Fact]
    public void End_not_after_start_is_rejected()
    {
        ShouldFail(e => e.Update("Title", null, Now.AddDays(1), Now.AddDays(1), null, Now), "endsAt");
    }

    [Fact]
    public void A_failed_update_changes_nothing()
    {
        var updated = NewEvent();

        Should.Throw<DomainValidationException>(() => updated.Update("New", null, Now.AddDays(2), Now.AddDays(1), null, Now));

        updated.Title.ShouldBe("Original");
        updated.StartsAt.ShouldBe(OriginalStart);
    }

    private static Event NewEvent() => Event.Create("Original", "Original description", OriginalStart, OriginalStart.AddHours(3), null, CreatedAt);

    private static void ShouldFail(Action<Event> update, string field)
    {
        var target = NewEvent();
        var exception = Should.Throw<DomainValidationException>(() => update(target));
        exception.Field.ShouldBe(field);
    }
}
