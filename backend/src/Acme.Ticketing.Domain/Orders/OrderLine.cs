using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Domain.Orders;

/// <summary>
/// One ticket type of an order with a snapshot of its name and price at placement (data-model.md "OrderLine", research
/// R56). Created only by <see cref="Order.Place"/>; never changed afterwards. The ticket type reference becomes
/// <see langword="null"/> when the ticket type is later deleted; the name and price stay.
/// </summary>
public sealed class OrderLine : Entity, ITenantOwned
{
    private OrderLine()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid OrderId { get; private set; }

    public Guid? TicketTypeId { get; private set; }

    public string TicketTypeName { get; private set; } = string.Empty;

    public decimal UnitPrice { get; private set; }

    public int Quantity { get; private set; }

    public decimal LineTotal { get; private set; }

    internal static OrderLine Create(Guid orderId, Guid ticketTypeId, string ticketTypeName, decimal unitPrice, int quantity) => new()
    {
        OrderId = orderId,
        TicketTypeId = ticketTypeId,
        TicketTypeName = ticketTypeName,
        UnitPrice = unitPrice,
        Quantity = quantity,
        LineTotal = unitPrice * quantity,
    };
}
