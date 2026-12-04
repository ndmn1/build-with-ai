using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Domain.Orders;

/// <summary>
/// One admission of a paid order (data-model.md "Ticket", research R61). Its code is 128 random bits in Crockford
/// Base32, unique across every organizer, and carries no meaning. Issued only by the order when it becomes paid, and
/// voided only by the order's refund.
/// </summary>
public sealed class Ticket : Entity, ITenantOwned
{
    public const int CodeLength = 26;

    private Ticket()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid OrderId { get; private set; }

    public Guid EventId { get; private set; }

    public Guid OrderLineId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public TicketStatus Status { get; private set; }

    internal static Ticket Create(Guid orderId, Guid eventId, Guid orderLineId, string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length != CodeLength)
        {
            throw new InvalidOperationException($"A ticket code must be {CodeLength} characters.");
        }

        return new Ticket
        {
            OrderId = orderId,
            EventId = eventId,
            OrderLineId = orderLineId,
            Code = code,
            Status = TicketStatus.Valid,
        };
    }

    internal void Void() => Status = TicketStatus.Void;
}
