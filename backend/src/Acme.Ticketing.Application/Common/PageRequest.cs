namespace Acme.Ticketing.Application.Common;

/// <summary>Offset paging input: 1-based page number and page size (API-09).</summary>
public sealed record PageRequest(int Page, int PageSize)
{
    public const int DefaultPageSize = 20;

    public const int MaxPageSize = 100;

    public int Skip => (Page - 1) * PageSize;
}
