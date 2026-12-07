namespace Acme.Ticketing.Domain.DomainEvents;

/// <summary>
/// The kinds of change an <see cref="EventChanged"/> can name, in the fixed order they are listed. <c>status</c> is part
/// of the contract but no event field raises it yet (an event has no status of its own today).
/// </summary>
public static class EventChangeKind
{
    public const string Title = "title";

    public const string Dates = "dates";

    public const string Status = "status";

    public const string Venue = "venue";

    public const string Price = "price";

    public const string Capacity = "capacity";

    public static IReadOnlyList<string> All { get; } = [Title, Dates, Status, Venue, Price, Capacity];

    public static bool IsValid(string? kind) => kind is not null && All.Contains(kind);

    /// <summary>The distinct valid kinds of <paramref name="kinds"/>, in the fixed order.</summary>
    public static IReadOnlyList<string> Order(IEnumerable<string> kinds) => [.. All.Where(kinds.Contains)];
}
