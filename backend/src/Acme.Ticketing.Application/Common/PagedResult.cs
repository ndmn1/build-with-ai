using System.Collections;

namespace Acme.Ticketing.Application.Common;

/// <summary>Non-generic view of a page, used by the API envelope to fill <c>meta</c>.</summary>
public interface IPagedResult
{
    IEnumerable Items { get; }

    int Page { get; }

    int PageSize { get; }

    int TotalCount { get; }

    int TotalPages { get; }

    /// <summary>List-specific values added to <c>meta</c> next to the paging fields, or <see langword="null"/> for none.</summary>
    IReadOnlyDictionary<string, object>? Extra { get; }
}

/// <summary>
/// One page of results plus paging information. <c>Extra</c> holds list-specific <c>meta</c> values, for example
/// the ticket type list's <c>ticketsOffered</c> (research R47).
/// </summary>
public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyDictionary<string, object>? Extra = null) : IPagedResult
{
    /// <summary>0 when there are no results; otherwise the number of pages needed for all results.</summary>
    public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    IEnumerable IPagedResult.Items => Items;

    public PagedResult<TOut> Map<TOut>(Func<T, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new PagedResult<TOut>([.. Items.Select(map)], Page, PageSize, TotalCount, Extra);
    }
}
