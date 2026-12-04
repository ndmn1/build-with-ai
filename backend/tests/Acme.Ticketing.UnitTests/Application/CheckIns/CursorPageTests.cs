using Acme.Ticketing.Application.Common;

namespace Acme.Ticketing.UnitTests.Application.CheckIns;

/// <summary>Feature 006 research R88: the opaque cursor and the page it builds.</summary>
public sealed class CursorPageTests
{
    private sealed record Row(DateTimeOffset At, Guid Id);

    private static (DateTimeOffset, Guid) Position(Row row) => (row.At, row.Id);

    [Fact]
    public void The_cursor_round_trips_the_time_and_the_id()
    {
        var at = new DateTimeOffset(2026, 12, 5, 18, 2, 11, TimeSpan.Zero).AddTicks(1230);
        var id = Guid.CreateVersion7();

        var cursor = CursorCodec.Encode(at, id);

        CursorCodec.TryDecode(cursor, out var decodedAt, out var decodedId).ShouldBeTrue();
        decodedAt.ShouldBe(at);
        decodedId.ShouldBe(id);
        cursor.ShouldMatch("^[A-Za-z0-9_-]+$");
    }

    [Fact]
    public void A_time_with_an_offset_round_trips_as_the_same_instant()
    {
        var at = new DateTimeOffset(2026, 12, 5, 18, 2, 11, TimeSpan.FromHours(7));

        CursorCodec.TryDecode(CursorCodec.Encode(at, Guid.NewGuid()), out var decoded, out _).ShouldBeTrue();

        decoded.UtcTicks.ShouldBe(at.UtcTicks);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64 at all!!")]
    [InlineData("%%%")]
    [InlineData("MTIz")]
    [InlineData("YWJj.ZGVm")]
    public void A_malformed_cursor_fails_without_throwing(string? cursor)
    {
        CursorCodec.TryDecode(cursor, out _, out _).ShouldBeFalse();
    }

    [Fact]
    public void A_truncated_or_oversized_cursor_fails_without_throwing()
    {
        var cursor = CursorCodec.Encode(DateTimeOffset.UtcNow, Guid.NewGuid());

        CursorCodec.TryDecode(cursor[..^6], out _, out _).ShouldBeFalse();
        CursorCodec.TryDecode(new string('A', 5_000), out _, out _).ShouldBeFalse();
    }

    [Fact]
    public void A_cursor_with_a_non_numeric_time_or_a_bad_id_fails()
    {
        string Wrap(string text) => System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.ASCII.GetBytes(text));

        CursorCodec.TryDecode(Wrap("abc." + Guid.NewGuid().ToString("N")), out _, out _).ShouldBeFalse();
        CursorCodec.TryDecode(Wrap("123.not-a-guid"), out _, out _).ShouldBeFalse();
        CursorCodec.TryDecode(Wrap("-5." + Guid.NewGuid().ToString("N")), out _, out _).ShouldBeFalse();
        CursorCodec.TryDecode(Wrap("99999999999999999999." + Guid.NewGuid().ToString("N")), out _, out _).ShouldBeFalse();
    }

    [Fact]
    public void The_last_page_has_no_next_cursor_and_no_more()
    {
        var rows = Enumerable.Range(0, 3).Select(i => new Row(DateTimeOffset.UtcNow.AddMinutes(-i), Guid.CreateVersion7())).ToList();

        var page = CursorPage.From(rows, 5, Position);

        page.Items.Count.ShouldBe(3);
        page.PageSize.ShouldBe(5);
        page.HasMore.ShouldBeFalse();
        page.NextCursor.ShouldBeNull();
    }

    [Fact]
    public void A_page_of_exactly_the_page_size_has_no_more()
    {
        var rows = Enumerable.Range(0, 5).Select(i => new Row(DateTimeOffset.UtcNow.AddMinutes(-i), Guid.CreateVersion7())).ToList();

        var page = CursorPage.From(rows, 5, Position);

        page.HasMore.ShouldBeFalse();
        page.NextCursor.ShouldBeNull();
    }

    [Fact]
    public void A_surplus_row_reports_more_and_is_trimmed_and_the_cursor_points_at_the_last_row_kept()
    {
        var rows = Enumerable.Range(0, 6).Select(i => new Row(DateTimeOffset.UtcNow.AddMinutes(-i), Guid.CreateVersion7())).ToList();

        var page = CursorPage.From(rows, 5, Position);

        page.Items.Count.ShouldBe(5);
        page.Items.ShouldBe(rows.Take(5));
        page.HasMore.ShouldBeTrue();
        CursorCodec.TryDecode(page.NextCursor, out var at, out var id).ShouldBeTrue();
        at.ShouldBe(rows[4].At);
        id.ShouldBe(rows[4].Id);
    }

    [Fact]
    public void An_empty_result_is_an_empty_last_page()
    {
        var page = CursorPage.From(new List<Row>(), 20, Position);

        page.Items.ShouldBeEmpty();
        page.HasMore.ShouldBeFalse();
        page.NextCursor.ShouldBeNull();
    }

    [Fact]
    public void Map_keeps_the_paging_information()
    {
        var rows = Enumerable.Range(0, 4).Select(i => new Row(DateTimeOffset.UtcNow.AddMinutes(-i), Guid.CreateVersion7())).ToList();
        var page = CursorPage.From(rows, 3, Position);

        var mapped = page.Map(row => row.Id);

        mapped.Items.ShouldBe(rows.Take(3).Select(r => r.Id));
        mapped.PageSize.ShouldBe(3);
        mapped.HasMore.ShouldBeTrue();
        mapped.NextCursor.ShouldBe(page.NextCursor);
    }
}
