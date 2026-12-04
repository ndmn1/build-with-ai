namespace Acme.Ticketing.Application.CheckIns;

/// <summary>
/// One page of an event's check-ins as the API asks for it (contracts/check-ins-api.md "list"). <c>Cursor</c> is the opaque
/// value of a previous page; the filters are exact (gate ignoring case) and the time range is inclusive on both bounds.
/// </summary>
public sealed record ListCheckInsCommand(
    Guid EventId,
    string? Cursor,
    int PageSize,
    string? Gate,
    string? StaffId,
    DateTimeOffset? From,
    DateTimeOffset? To)
{
    public const int DefaultPageSize = 20;

    public const int MaxPageSize = 100;
}

/// <summary>
/// The decoded query the repository runs: rows strictly after the position <c>(CursorAt, CursorId)</c> in
/// <c>checked_in_at DESC, id DESC</c> order, <c>PageSize + 1</c> of them.
/// </summary>
public sealed record ListCheckInsQuery(
    Guid EventId,
    int PageSize,
    DateTimeOffset? CursorAt,
    Guid? CursorId,
    string? Gate,
    string? StaffId,
    DateTimeOffset? From,
    DateTimeOffset? To);
