namespace Acme.Ticketing.Domain.Orders;

/// <summary>
/// The stored status of an order (data-model.md <c>Order.Status</c>). Stored as snake_case text; the API shows the
/// effective status in camelCase (<see cref="Order.EffectiveStatus"/>).
/// </summary>
public enum OrderStatus
{
    AwaitingPayment,
    Paid,
    Cancelled,
    Expired,
    Refunded,
}

/// <summary>A charge of the order total, or a refund of it (data-model.md <c>Payment.Kind</c>).</summary>
public enum PaymentKind
{
    Charge,
    Refund,
}

/// <summary>Where one payment attempt stands (data-model.md <c>Payment.Outcome</c>).</summary>
public enum PaymentOutcome
{
    /// <summary>Started and committed; the provider call may still be running.</summary>
    Pending,
    Succeeded,
    Declined,

    /// <summary>Rejected by the provider (invalid token) or found not to exist (<c>no charge</c> / <c>no refund</c>).</summary>
    Failed,

    /// <summary>The provider did not answer in time; resolved later by a lookup.</summary>
    Unknown,
}

/// <summary>Whether a ticket admits its holder (data-model.md <c>Ticket.Status</c>).</summary>
public enum TicketStatus
{
    Valid,
    Void,
}

/// <summary>The text forms of the order enums: snake_case in the database, camelCase in the API and audit records.</summary>
public static class OrderEnumText
{
    public static string ToApi(OrderStatus status) => status switch
    {
        OrderStatus.AwaitingPayment => "awaitingPayment",
        OrderStatus.Paid => "paid",
        OrderStatus.Cancelled => "cancelled",
        OrderStatus.Expired => "expired",
        OrderStatus.Refunded => "refunded",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static string ToStored(OrderStatus status) => status switch
    {
        OrderStatus.AwaitingPayment => "awaiting_payment",
        _ => ToApi(status),
    };

    public static OrderStatus ParseStoredStatus(string value) => value switch
    {
        "awaiting_payment" => OrderStatus.AwaitingPayment,
        "paid" => OrderStatus.Paid,
        "cancelled" => OrderStatus.Cancelled,
        "expired" => OrderStatus.Expired,
        "refunded" => OrderStatus.Refunded,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null),
    };

    /// <summary><c>awaitingPayment</c> → <see cref="OrderStatus.AwaitingPayment"/>; unknown text gives false.</summary>
    public static bool TryParseApiStatus(string? value, out OrderStatus status)
    {
        foreach (var candidate in Enum.GetValues<OrderStatus>())
        {
            if (string.Equals(ToApi(candidate), value, StringComparison.Ordinal))
            {
                status = candidate;
                return true;
            }
        }

        status = default;
        return false;
    }

    public static string ToText(PaymentKind kind) => kind switch
    {
        PaymentKind.Charge => "charge",
        PaymentKind.Refund => "refund",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static PaymentKind ParseKind(string value) => value switch
    {
        "charge" => PaymentKind.Charge,
        "refund" => PaymentKind.Refund,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null),
    };

    public static string ToText(PaymentOutcome outcome) => outcome switch
    {
        PaymentOutcome.Pending => "pending",
        PaymentOutcome.Succeeded => "succeeded",
        PaymentOutcome.Declined => "declined",
        PaymentOutcome.Failed => "failed",
        PaymentOutcome.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    public static PaymentOutcome ParseOutcome(string value) => value switch
    {
        "pending" => PaymentOutcome.Pending,
        "succeeded" => PaymentOutcome.Succeeded,
        "declined" => PaymentOutcome.Declined,
        "failed" => PaymentOutcome.Failed,
        "unknown" => PaymentOutcome.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null),
    };

    public static string ToText(TicketStatus status) => status switch
    {
        TicketStatus.Valid => "valid",
        TicketStatus.Void => "void",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static TicketStatus ParseTicketStatus(string value) => value switch
    {
        "valid" => TicketStatus.Valid,
        "void" => TicketStatus.Void,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null),
    };
}
