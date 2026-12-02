using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;

namespace Acme.Ticketing.UnitTests.Domain.Events;

/// <summary>data-model.md "Domain behaviour → Create": Event.Title, Description, StartsAt, EndsAt.</summary>
public sealed class EventCreateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = Now.AddDays(30);
    private static readonly DateTimeOffset End = Start.AddHours(3);

    [Fact]
    public void Create_sets_the_fields()
    {
        var created = Event.Create("Spring Jazz Night", "An evening of live jazz.", Start, End, null, Now);

        created.Title.ShouldBe("Spring Jazz Night");
        created.Description.ShouldBe("An evening of live jazz.");
        created.StartsAt.ShouldBe(Start);
        created.EndsAt.ShouldBe(End);
        created.IsDeleted.ShouldBeFalse();
        created.DeletedAt.ShouldBeNull();
        created.DeletedBy.ShouldBeNull();
        created.Id.Version.ShouldBe(7);
    }

    [Fact]
    public void Title_is_trimmed()
    {
        Event.Create("  Spring Jazz Night  ", null, Start, End, null, Now).Title.ShouldBe("Spring Jazz Night");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Title_is_required(string? title)
    {
        ShouldFail(() => Event.Create(title!, null, Start, End, null, Now), "title");
    }

    [Fact]
    public void Title_of_200_characters_after_trimming_is_accepted()
    {
        var title = new string('a', 200);

        Event.Create($"  {title}  ", null, Start, End, null, Now).Title.ShouldBe(title);
    }

    [Fact]
    public void Title_of_201_characters_is_rejected()
    {
        ShouldFail(() => Event.Create(new string('a', 201), null, Start, End, null, Now), "title");
    }

    [Fact]
    public void Description_of_4000_characters_is_accepted()
    {
        var description = new string('d', 4000);

        Event.Create("Title", description, Start, End, null, Now).Description.ShouldBe(description);
    }

    [Fact]
    public void Description_of_4001_characters_is_rejected()
    {
        ShouldFail(() => Event.Create("Title", new string('d', 4001), Start, End, null, Now), "description");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Empty_description_is_stored_as_null(string? description)
    {
        Event.Create("Title", description, Start, End, null, Now).Description.ShouldBeNull();
    }

    [Fact]
    public void Times_with_an_offset_are_normalised_to_utc()
    {
        var start = new DateTimeOffset(2027, 3, 1, 19, 0, 0, TimeSpan.FromHours(7));

        var created = Event.Create("Title", null, start, start.AddHours(3), null, Now);

        created.StartsAt.Offset.ShouldBe(TimeSpan.Zero);
        created.StartsAt.ShouldBe(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero));
        created.EndsAt.ShouldBe(new DateTimeOffset(2027, 3, 1, 15, 0, 0, TimeSpan.Zero));
        created.EndsAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void Times_are_truncated_to_whole_microseconds()
    {
        var created = Event.Create("Title", null, Start.AddTicks(7), End.AddTicks(19), null, Now);

        created.StartsAt.ShouldBe(Start);
        created.EndsAt.ShouldBe(End.AddTicks(10));
    }

    [Fact]
    public void End_equal_to_start_is_rejected()
    {
        ShouldFail(() => Event.Create("Title", null, Start, Start, null, Now), "endsAt");
    }

    [Fact]
    public void End_before_start_is_rejected()
    {
        ShouldFail(() => Event.Create("Title", null, Start, Start.AddMinutes(-1), null, Now), "endsAt");
    }

    [Fact]
    public void Start_in_the_past_is_rejected()
    {
        ShouldFail(() => Event.Create("Title", null, Now.AddSeconds(-1), End, null, Now), "startsAt");
    }

    [Fact]
    public void Start_equal_to_now_is_accepted()
    {
        Event.Create("Title", null, Now, Now.AddHours(1), null, Now).StartsAt.ShouldBe(Now);
    }

    private static void ShouldFail(Action create, string field)
    {
        var exception = Should.Throw<DomainValidationException>(create);
        exception.Field.ShouldBe(field);
        exception.Message.ShouldNotBeNullOrWhiteSpace();
    }
}
