using System.Buffers.Text;
using System.Collections;
using System.Globalization;
using System.Text;

namespace Acme.Ticketing.Application.Common;

/// <summary>Non-generic view of a cursor page, used by the API envelope to fill <c>meta</c> (feature 006 research R88).</summary>
public interface ICursorPagedResult
{
    IEnumerable Items { get; }

    int PageSize { get; }

    /// <summary>The cursor of the next page; <see langword="null"/> on the last page, where <c>meta</c> leaves it out.</summary>
    string? NextCursor { get; }

    bool HasMore { get; }
}

/// <summary>
/// One page of a list read by position: no total, no page number, and a cursor to the next page. The cursor is the last
/// row's <c>(time, id)</c>, so a row added while someone pages is neither skipped nor repeated.
/// </summary>
public sealed record CursorPage<T>(IReadOnlyList<T> Items, int PageSize, string? NextCursor, bool HasMore) : ICursorPagedResult
{
    IEnumerable ICursorPagedResult.Items => Items;

    public CursorPage<TOut> Map<TOut>(Func<T, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new CursorPage<TOut>([.. Items.Select(map)], PageSize, NextCursor, HasMore);
    }
}

/// <summary>Builds <see cref="CursorPage{T}"/> values.</summary>
public static class CursorPage
{
    /// <summary>
    /// Builds the page from <paramref name="rows"/> read with <c>pageSize + 1</c> rows: a surplus row means there is a next
    /// page and is dropped, and the cursor points at the last row kept.
    /// </summary>
    public static CursorPage<T> From<T>(IReadOnlyList<T> rows, int pageSize, Func<T, (DateTimeOffset At, Guid Id)> position)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(position);
        var hasMore = rows.Count > pageSize;
        IReadOnlyList<T> items = hasMore ? [.. rows.Take(pageSize)] : rows;
        string? next = null;
        if (hasMore)
        {
            var (at, id) = position(items[^1]);
            next = CursorCodec.Encode(at, id);
        }

        return new CursorPage<T>(items, pageSize, next, hasMore);
    }
}

/// <summary>
/// The opaque cursor: <c>base64url("&lt;utc ticks&gt;.&lt;id&gt;")</c> of a row's position. Anything that does not decode is
/// refused as a validation error, never an exception.
/// </summary>
public static class CursorCodec
{
    private const int MaxLength = 128;

    public static string Encode(DateTimeOffset at, Guid id)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{at.UtcTicks}.{id:N}");
        return Base64Url.EncodeToString(Encoding.ASCII.GetBytes(text));
    }

    public static bool TryDecode(string? cursor, out DateTimeOffset at, out Guid id)
    {
        at = default;
        id = default;
        if (string.IsNullOrEmpty(cursor) || cursor.Length > MaxLength)
        {
            return false;
        }

        string text;
        try
        {
            text = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor));
        }
        catch (FormatException)
        {
            return false;
        }

        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0
            || !long.TryParse(text.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTime.MaxValue.Ticks
            || !Guid.TryParseExact(text.AsSpan(dot + 1), "N", out id))
        {
            return false;
        }

        at = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }
}
