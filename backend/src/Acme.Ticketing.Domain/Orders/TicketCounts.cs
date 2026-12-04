namespace Acme.Ticketing.Domain.Orders;

/// <summary>
/// Sold and held admissions per ticket type at one moment, computed from order rows (research R55): sold = admissions of
/// <c>paid</c> orders; held = admissions of orders whose effective status is awaiting payment. The input to
/// <see cref="Order.Place"/>, the FR-321 rules and the ticket type responses.
/// </summary>
public sealed class TicketCounts
{
    private readonly Dictionary<Guid, (int Sold, int Held)> _counts;

    public TicketCounts(IReadOnlyDictionary<Guid, (int Sold, int Held)> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        _counts = new Dictionary<Guid, (int Sold, int Held)>(counts);
    }

    /// <summary>No ticket sold or held anywhere.</summary>
    public static TicketCounts None { get; } = new(new Dictionary<Guid, (int Sold, int Held)>());

    public int SoldOf(Guid ticketTypeId) => _counts.TryGetValue(ticketTypeId, out var c) ? c.Sold : 0;

    public int HeldOf(Guid ticketTypeId) => _counts.TryGetValue(ticketTypeId, out var c) ? c.Held : 0;

    public int SoldOrHeldOf(Guid ticketTypeId) => SoldOf(ticketTypeId) + HeldOf(ticketTypeId);

    /// <summary><paramref name="quantity"/> − sold − held, never below 0 and never above <paramref name="quantity"/>.</summary>
    public int AvailableOf(Guid ticketTypeId, int quantity) =>
        (int)Math.Clamp((long)quantity - SoldOf(ticketTypeId) - HeldOf(ticketTypeId), 0, Math.Max(0, quantity));
}
