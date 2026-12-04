using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.TicketTypes;

namespace Acme.Ticketing.UnitTests.Domain.Orders;

/// <summary>Shared arrangement for the order aggregate tests: an event on sale with ticket types, and orders in each state.</summary>
internal static class OrderTestData
{
    public const int HoldMinutes = 15;

    public const int GraceMinutes = 10;

    public const int MaxTickets = 10;

    public const int MaxDeclines = 5;

    public static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private static int _codes;

    public static Event NewEvent(DateTimeOffset? endsAt = null)
    {
        var start = Now.AddDays(10);
        return Event.Create("Spring Concert", null, start, endsAt ?? start.AddHours(3), null, Now.AddDays(-1));
    }

    public static TicketType AddType(
        Event owner,
        string name = "General admission",
        decimal price = 25m,
        int quantity = 100,
        DateTimeOffset? salesStartsAt = null,
        DateTimeOffset? salesEndsAt = null,
        string currency = "EUR") =>
        owner.AddTicketType(name, null, price, currency, quantity, salesStartsAt, salesEndsAt, Now.AddDays(-1));

    public static string NextCode() => $"CODE{Interlocked.Increment(ref _codes):D22}";

    public static Order Place(
        Event owner,
        IReadOnlyList<OrderLineRequest> lines,
        TicketCounts? counts = null,
        DateTimeOffset? now = null,
        string buyerName = "Ada Attendee",
        string buyerEmail = "Ada@Example.com",
        Func<string>? codes = null) =>
        Order.Place(
            owner,
            lines,
            buyerName,
            buyerEmail,
            "attendee-1",
            "key-1",
            counts ?? TicketCounts.None,
            now ?? Now,
            HoldMinutes,
            MaxTickets,
            codes ?? NextCode);

    /// <summary>An order of 3 × 25.00 EUR awaiting payment, placed at <see cref="Now"/>.</summary>
    public static (Order Order, TicketType Type) Awaiting()
    {
        var owner = NewEvent();
        var type = AddType(owner);
        return (Place(owner, [new OrderLineRequest(type.Id, 3)]), type);
    }

    /// <summary>A paid order with one succeeded charge and its tickets.</summary>
    public static Order Paid()
    {
        var (order, _) = Awaiting();
        var charge = order.StartPayment("pay-1", Now.AddMinutes(1), GraceMinutes, MaxDeclines);
        order.CompletePayment(charge.Id, "ch_1", Now.AddMinutes(2), NextCode);
        Clear(order);
        return order;
    }

    public static IReadOnlyList<PendingAuditEntry> AuditOf(Order order) => ((IRecordsAuditEvents)order).PendingAuditEntries;

    public static void Clear(Order order) => ((IRecordsAuditEvents)order).ClearPendingAuditEntries();
}
