using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Domain.Orders;

/// <summary>
/// An order asked for more tickets of one or more ticket types than are available (FR-303, FR-304). Lists every short
/// ticket type, so the API can answer with all of them at once (contracts/my-orders-api.md "Place"). Also the answer a
/// purchase that lost a race gets: never a 409.
/// </summary>
public sealed class NotEnoughTicketsException : DomainValidationException
{
    public NotEnoughTicketsException(IReadOnlyList<TicketShortage> shortages)
        : base(Order.Fields.Lines, BuildMessage(shortages))
    {
        Shortages = shortages;
    }

    public NotEnoughTicketsException()
        : this([])
    {
    }

    public NotEnoughTicketsException(string message)
        : base(Order.Fields.Lines, message)
    {
        Shortages = [];
    }

    public NotEnoughTicketsException(string message, Exception innerException)
        : base(message, innerException)
    {
        Shortages = [];
    }

    public IReadOnlyList<TicketShortage> Shortages { get; }

    /// <summary>The message for one short ticket type, as in <c>errors.lines[i].quantity</c>.</summary>
    public static string ShortageMessage(TicketShortage shortage)
    {
        ArgumentNullException.ThrowIfNull(shortage);
        return shortage.Available switch
        {
            0 => $"No tickets of {shortage.TicketTypeName} remain.",
            1 => $"Only 1 ticket of {shortage.TicketTypeName} remains.",
            _ => $"Only {shortage.Available} tickets of {shortage.TicketTypeName} remain.",
        };
    }

    private static string BuildMessage(IReadOnlyList<TicketShortage> shortages) =>
        shortages is null || shortages.Count == 0
            ? "Not enough tickets are available."
            : string.Join(" ", shortages.Select(ShortageMessage));
}

/// <summary>One ticket type of an order that has fewer tickets left than the order asked for; <c>LineIndex</c> is its line.</summary>
public sealed record TicketShortage(int LineIndex, Guid TicketTypeId, string TicketTypeName, int Requested, int Available);
