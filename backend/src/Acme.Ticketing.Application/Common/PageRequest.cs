namespace Acme.Ticketing.Application.Common;

/// <summary>Offset paging input: 1-based page number and page size (API-09).</summary>
public sealed record PageRequest(int Page, int PageSize)
{
    public const int DefaultPageSize = 20;

    public const int MaxPageSize = 100;

    /// <summary>Items before this page. A <see cref="long"/>, so the largest page number can't overflow.</summary>
    public long Skip => (Page - 1L) * PageSize;

    /// <summary>
    /// The offset to query with, or <see langword="null"/> when the page starts after the last of
    /// <paramref name="totalCount"/> items: the page is then empty and needs no query (edge case "a page
    /// beyond the last page"). A non-null result is always below <paramref name="totalCount"/>, so it fits an int.
    /// </summary>
    public int? SkipWithin(int totalCount) => Skip < totalCount ? (int)Skip : null;
}
