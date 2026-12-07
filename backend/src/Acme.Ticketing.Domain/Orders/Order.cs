using System.Globalization;
using System.Text.RegularExpressions;
using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Reference;
using Acme.Ticketing.Domain.TicketTypes;

namespace Acme.Ticketing.Domain.Orders;

/// <summary>
/// An attendee's order for tickets of one event, and the aggregate root of its lines, payment attempts and tickets
/// (data-model.md "Order", research R54). Every status rule is here: placement and availability, the hold and the
/// payment grace period, one payment or refund in flight at a time, the decline limit, tickets only for paid orders,
/// and the automatic reversal of a charge confirmed after the order expired. Expiry is evaluated from time
/// (<see cref="EffectiveStatus"/>) and stored by the first write after it (<see cref="Expire"/>). Audited actions are
/// raised as <see cref="PendingAuditEntry"/> items (research R64). Tenant, audit, version and deletion fields are written
/// by persistence only.
/// </summary>
public sealed partial class Order : Entity, ITenantOwned, ISoftDeletable, IRecordsAuditEvents, IRaisesDomainEvents
{
    public const string ItemType = "order";

    public const int AttendeeIdMaxLength = 100;

    public const int BuyerNameMaxLength = 200;

    public const int BuyerEmailMaxLength = 254;

    public const int RequestKeyMaxLength = 100;

    public const int MaxLines = 10;

    public const string NotOnSaleMessage = "The event is not on sale.";

    public const string NotPartOfEventMessage = "This ticket type is not part of the event.";

    public const string PaymentInProgressMessage = "A payment for this order is in progress.";

    public const string RefundInProgressMessage = "A refund for this order is in progress.";

    public const string CancelNotAllowedMessage = "Only orders awaiting payment can be cancelled.";

    public const string AlreadyRefundedMessage = "This order is already refunded.";

    public const string RefundNotAllowedMessage = "Only paid orders can be refunded.";

    public const string ExpiredDuringPaymentMessage = "This order expired before the payment completed; the charge is being refunded.";

    public const string EventDeletedMessage = "This order can't be paid because its event was deleted.";

    public const string BuyerNameRequiredMessage = "Buyer name is required.";

    public const string BuyerEmailMessage = "Buyer email must be a valid email address of at most 254 characters.";

    public const string LinesCountMessage = "An order must have between 1 and 10 lines.";

    public const string QuantityMessage = "Quantity must be 1 or more.";

    public const string DuplicateTicketTypeMessage = "Each ticket type may appear only once in an order.";

    private readonly List<OrderLine> _lines = [];
    private readonly List<Payment> _payments = [];
    private readonly List<Ticket> _tickets = [];
    private readonly List<PendingAuditEntry> _pendingAuditEntries = [];
    private readonly List<DomainEvent> _pendingDomainEvents = [];

    private Order()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid EventId { get; private set; }

    /// <summary>The buyer's <c>sub</c> claim.</summary>
    public string AttendeeId { get; private set; } = string.Empty;

    public string BuyerName { get; private set; } = string.Empty;

    public string BuyerEmail { get; private set; } = string.Empty;

    /// <summary>Lower-cased <see cref="BuyerEmail"/>, for the organizer's exact, case-insensitive filter (research R63).</summary>
    public string BuyerEmailNormalized { get; private set; } = string.Empty;

    public OrderStatus Status { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public decimal Total { get; private set; }

    public int TicketCount { get; private set; }

    /// <summary>Placement time + hold; <see langword="null"/> for a 0-total order, which is paid at once (FR-331).</summary>
    public DateTimeOffset? HoldExpiresAt { get; private set; }

    /// <summary>Set while a charge is pending or unknown: the tickets stay held until then (research R54, R59).</summary>
    public DateTimeOffset? PaymentGraceEndsAt { get; private set; }

    public int DeclinedPaymentCount { get; private set; }

    /// <summary>The <c>Idempotency-Key</c> the order was placed with (research R57).</summary>
    public string RequestKey { get; private set; } = string.Empty;

    public DateTimeOffset PlacedAt { get; private set; }

    public DateTimeOffset? PaidAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public DateTimeOffset? ExpiredAt { get; private set; }

    public DateTimeOffset? RefundedAt { get; private set; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public string? DeletedBy { get; private set; }

    public IReadOnlyCollection<OrderLine> Lines => _lines.AsReadOnly();

    /// <summary>Every charge and refund attempt, in the order they were made.</summary>
    public IReadOnlyCollection<Payment> Payments => _payments.AsReadOnly();

    public IReadOnlyCollection<Ticket> Tickets => _tickets.AsReadOnly();

    string IRecordsAuditEvents.AuditItemType => ItemType;

    IReadOnlyList<PendingAuditEntry> IRecordsAuditEvents.PendingAuditEntries => _pendingAuditEntries.AsReadOnly();

    /// <summary>The latest charge attempt, or <see langword="null"/> before any.</summary>
    public Payment? LatestCharge => _payments.Where(p => p.Kind == PaymentKind.Charge).OrderBy(p => p.AttemptedAt).ThenBy(p => p.Id).LastOrDefault();

    void IRecordsAuditEvents.ClearPendingAuditEntries() => _pendingAuditEntries.Clear();

    IReadOnlyList<DomainEvent> IRaisesDomainEvents.PendingDomainEvents => _pendingDomainEvents.AsReadOnly();

    void IRaisesDomainEvents.ClearPendingDomainEvents() => _pendingDomainEvents.Clear();

    /// <summary>
    /// True when <paramref name="email"/> (trimmed) is at most 254 characters and looks like <c>local@domain.tld</c>.
    /// The API validator uses the same rule (API-04).
    /// </summary>
    public static bool IsValidEmail(string? email)
    {
        var trimmed = email?.Trim();
        return !string.IsNullOrEmpty(trimmed) && trimmed.Length <= BuyerEmailMaxLength && EmailPattern().IsMatch(trimmed);
    }

    /// <summary>
    /// Places an order (data-model.md "State transitions" <c>Place</c>). Checks in order: the field rules (FR-301), the
    /// event is on sale, every ticket type belongs to the event and is in its sales period (FR-302), and every quantity
    /// is available in <paramref name="counts"/> (FR-303; all short types are reported together). Prices and names are
    /// copied. A total above 0 waits for payment with a hold of <paramref name="holdMinutes"/>; a total of 0 is paid at
    /// once with its tickets issued (FR-331). <paramref name="nextCode"/> gives one new ticket code per call.
    /// </summary>
    public static Order Place(
        Event @event,
        IReadOnlyList<OrderLineRequest> lines,
        string buyerName,
        string buyerEmail,
        string attendeeId,
        string requestKey,
        TicketCounts counts,
        DateTimeOffset now,
        int holdMinutes,
        int maxTickets,
        Func<string> nextCode)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(nextCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(attendeeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestKey);

        var at = UtcMicroseconds(now);
        var (name, email) = ValidateFields(lines, buyerName, buyerEmail, maxTickets);

        if (@event.IsDeleted || @event.EndsAt <= at)
        {
            throw new DomainValidationException(Fields.EventId, NotOnSaleMessage);
        }

        var ticketTypes = new List<TicketType>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var ticketType = @event.TicketTypes.FirstOrDefault(t => t.Id == lines[i].TicketTypeId)
                ?? throw new DomainValidationException(Fields.LineTicketTypeId(i), NotPartOfEventMessage);
            if (!IsOnSale(ticketType, at))
            {
                throw new DomainValidationException(Fields.LineTicketTypeId(i), $"{ticketType.Name} is not on sale.");
            }

            ticketTypes.Add(ticketType);
        }

        var shortages = new List<TicketShortage>();
        for (var i = 0; i < lines.Count; i++)
        {
            var available = counts.AvailableOf(ticketTypes[i].Id, ticketTypes[i].Quantity);
            if (lines[i].Quantity > available)
            {
                shortages.Add(new TicketShortage(i, ticketTypes[i].Id, ticketTypes[i].Name, lines[i].Quantity, available));
            }
        }

        if (shortages.Count > 0)
        {
            throw new NotEnoughTicketsException(shortages);
        }

        var currency = ticketTypes[0].Currency;
        var order = new Order
        {
            EventId = @event.Id,
            AttendeeId = attendeeId,
            BuyerName = name,
            BuyerEmail = email,
            BuyerEmailNormalized = email.ToLowerInvariant(),
            Currency = currency,
            RequestKey = requestKey,
            PlacedAt = at,
        };

        for (var i = 0; i < lines.Count; i++)
        {
            order._lines.Add(OrderLine.Create(order.Id, ticketTypes[i].Id, ticketTypes[i].Name, ticketTypes[i].Price, lines[i].Quantity));
        }

        order.Total = CurrencyCodes.NormalizeScale(order._lines.Sum(l => l.LineTotal), currency);
        order.TicketCount = order._lines.Sum(l => l.Quantity);

        if (order.Total == 0)
        {
            order.Status = OrderStatus.Paid;
            order.PaidAt = at;
            order.IssueTickets(nextCode);
            order.Raise("placed", order.PlacedChanges(), bySystem: false);
            order.Raise("paid", order.PaidChanges(oldStatus: null, providerReference: null), bySystem: false);
            order._pendingDomainEvents.Add(new TicketPurchased(at, order.Id, order.EventId, order.TicketTypeQuantities()));
            order._pendingDomainEvents.Add(new OrderPaid(at, order.Id, order.EventId, order.TicketTypeQuantities()));
        }
        else
        {
            order.Status = OrderStatus.AwaitingPayment;
            order.HoldExpiresAt = at.AddMinutes(holdMinutes);
            order.Raise("placed", order.PlacedChanges(), bySystem: false);
            order._pendingDomainEvents.Add(new TicketPurchased(at, order.Id, order.EventId, order.TicketTypeQuantities()));
        }

        return order;
    }

    /// <summary>data-model.md "Effective status": an order awaiting payment whose hold and grace period have both ended is expired.</summary>
    public OrderStatus EffectiveStatus(DateTimeOffset now)
    {
        var at = UtcMicroseconds(now);
        return Status == OrderStatus.AwaitingPayment
            && HoldExpiresAt is { } hold && hold <= at
            && (PaymentGraceEndsAt is null || PaymentGraceEndsAt <= at)
            ? OrderStatus.Expired
            : Status;
    }

    /// <summary>Its admissions count as held: awaiting payment with the hold or the grace period still running.</summary>
    public bool HoldsTickets(DateTimeOffset now) => EffectiveStatus(now) == OrderStatus.AwaitingPayment;

    /// <summary>Its admissions count as sold.</summary>
    public bool SellsTickets => Status == OrderStatus.Paid;

    public Payment? FindPayment(Guid attemptId) => _payments.Find(p => p.Id == attemptId);

    /// <summary>The charge attempt made with <paramref name="requestKey"/> that was not declined, if any.</summary>
    public Payment? FindCharge(string requestKey) =>
        _payments.LastOrDefault(p => p.Kind == PaymentKind.Charge && p.Outcome != PaymentOutcome.Declined
            && string.Equals(p.RequestKey, requestKey, StringComparison.Ordinal));

    /// <summary>The refund attempt made with <paramref name="requestKey"/> that was not declined, if any.</summary>
    public Payment? FindRefund(string requestKey) =>
        _payments.LastOrDefault(p => p.Kind == PaymentKind.Refund && p.Outcome != PaymentOutcome.Declined
            && string.Equals(p.RequestKey, requestKey, StringComparison.Ordinal));

    /// <summary>
    /// Attempts the next resolution must settle with the provider (data-model.md "Resolution"): every <c>unknown</c>
    /// attempt and every <c>pending</c> one started before <paramref name="staleBefore"/>.
    /// </summary>
    public IReadOnlyList<Payment> AttemptsToResolve(DateTimeOffset staleBefore) =>
        [.. _payments.Where(p => p.Outcome == PaymentOutcome.Unknown || (p.Outcome == PaymentOutcome.Pending && p.AttemptedAt < staleBefore))];

    /// <summary>
    /// Starts a charge of the total (<c>StartPayment</c>): the order must be awaiting payment with its hold running, have
    /// fewer than <paramref name="maxDeclinedPayments"/> declines and no charge in flight. Sets the grace period.
    /// </summary>
    public Payment StartPayment(string requestKey, DateTimeOffset now, int graceMinutes, int maxDeclinedPayments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestKey);
        EnsurePayable(now, maxDeclinedPayments);

        var payment = Payment.Create(Id, PaymentKind.Charge, Total, Currency, requestKey, chargePaymentId: null, now);
        _payments.Add(payment);
        PaymentGraceEndsAt = HoldExpiresAt!.Value.AddMinutes(graceMinutes);
        return payment;
    }

    /// <summary>
    /// The charge succeeded while the order still holds its tickets (<c>CompletePayment</c>): paid, one ticket per admission,
    /// grace cleared. Valid after the hold end while the grace period runs (US3-5). Never after it: callers use
    /// <see cref="ReverseLateCharge"/> instead, so no ticket is ever issued after the grace end.
    /// </summary>
    public void CompletePayment(Guid attemptId, string? providerReference, DateTimeOffset now, Func<string> nextCode)
    {
        ArgumentNullException.ThrowIfNull(nextCode);
        var attempt = InFlight(attemptId, PaymentKind.Charge);
        if (EffectiveStatus(now) != OrderStatus.AwaitingPayment)
        {
            throw new InvalidOperationException("Only an order that still holds its tickets can be paid; reverse a late charge instead.");
        }

        attempt.Succeed(providerReference, now);
        Status = OrderStatus.Paid;
        PaidAt = UtcMicroseconds(now);
        PaymentGraceEndsAt = null;
        IssueTickets(nextCode);
        Raise("paid", PaidChanges(OrderStatus.AwaitingPayment, attempt.ProviderReference), bySystem: false);
        _pendingDomainEvents.Add(new OrderPaid(PaidAt.Value, Id, EventId, TicketTypeQuantities()));
    }

    /// <summary>The provider declined the charge: counted towards the decline limit; the hold is unchanged.</summary>
    public void DeclinePayment(Guid attemptId, string? reason, DateTimeOffset now)
    {
        InFlight(attemptId, PaymentKind.Charge).Decline(reason, now);
        DeclinedPaymentCount++;
        PaymentGraceEndsAt = null;
    }

    /// <summary>
    /// The provider refused the token (FR-330), or a lookup found no charge (<see cref="Payment.NoChargeReason"/>): the
    /// attempt failed, it is not a decline, and the hold rules apply again.
    /// </summary>
    public void RejectPayment(Guid attemptId, string? reason, DateTimeOffset now)
    {
        InFlight(attemptId, PaymentKind.Charge).Fail(reason, now);
        PaymentGraceEndsAt = null;
    }

    /// <summary>The provider did not answer in time: the attempt stays open and the tickets stay held until the grace end.</summary>
    public void MarkPaymentUnknown(Guid attemptId, DateTimeOffset now)
    {
        _ = now;
        Attempt(attemptId, PaymentKind.Charge).MarkUnknown();
    }

    /// <summary>
    /// Retries a charge the provider has no record of, with the same provider key (<c>RestartPayment</c>), while the hold
    /// still runs and nothing else is in flight.
    /// </summary>
    public void RestartPayment(Guid attemptId, DateTimeOffset now, int graceMinutes)
    {
        var attempt = Attempt(attemptId, PaymentKind.Charge);
        if (!attempt.WasNotFound(Payment.NoChargeReason))
        {
            throw new InvalidOperationException("Only a charge the provider has no record of can be restarted.");
        }

        if (EffectiveStatus(now) != OrderStatus.AwaitingPayment)
        {
            throw new DomainValidationException(Fields.OrderId, CannotBePaidMessage(EffectiveStatus(now)));
        }

        if (_payments.Exists(p => p.Kind == PaymentKind.Charge && p.IsInFlight))
        {
            throw new DomainConflictException(PaymentInProgressMessage);
        }

        if (HoldExpiresAt <= UtcMicroseconds(now))
        {
            throw new DomainValidationException(Fields.OrderId, CannotBePaidMessage(OrderStatus.Expired));
        }

        attempt.Restart(now);
        PaymentGraceEndsAt = HoldExpiresAt!.Value.AddMinutes(graceMinutes);
    }

    /// <summary>
    /// The charge turned out to have succeeded after the order expired (<c>ReverseLateCharge</c>, research R59): the order
    /// stays expired with no tickets (its expiry is stored if it wasn't yet), the charge is recorded as succeeded and an
    /// automatic refund of it is started. Returns that reversal attempt, to be sent to the provider.
    /// </summary>
    public Payment ReverseLateCharge(Guid attemptId, string? providerReference, DateTimeOffset now)
    {
        var attempt = InFlight(attemptId, PaymentKind.Charge);
        if (EffectiveStatus(now) != OrderStatus.Expired)
        {
            throw new InvalidOperationException("Only a charge of an expired order is reversed.");
        }

        if (Status == OrderStatus.AwaitingPayment)
        {
            Expire(now);
        }

        attempt.Succeed(providerReference, now);
        PaymentGraceEndsAt = null;
        return AddReversal(attempt, now);
    }

    /// <summary>
    /// Starts a new automatic refund of a late charge whose earlier reversal was declined. Returns it, to be sent to the
    /// provider at once.
    /// </summary>
    public Payment RetryReversal(Guid chargeAttemptId, DateTimeOffset now)
    {
        var charge = Attempt(chargeAttemptId, PaymentKind.Charge);
        if (charge.Outcome != PaymentOutcome.Succeeded || Status != OrderStatus.Expired)
        {
            throw new InvalidOperationException("Only a succeeded charge of an expired order is reversed.");
        }

        return AddReversal(charge, now);
    }

    /// <summary>The provider confirmed the automatic refund: the order and its tickets stay as they are; audited by the system.</summary>
    public void CompleteReversal(Guid attemptId, string? providerReference, DateTimeOffset now)
    {
        var attempt = InFlight(attemptId, PaymentKind.Refund);
        if (!attempt.IsReversal)
        {
            throw new InvalidOperationException("The attempt is not an automatic reversal.");
        }

        attempt.Succeed(providerReference, now);
        Raise(
            "charge-reversed",
            [
                new AuditChange(Fields.Amount, null, Text(attempt.Amount)),
                new AuditChange(Fields.Currency, null, attempt.Currency),
                new AuditChange(Fields.ProviderReference, null, attempt.ProviderReference),
            ],
            bySystem: true);
    }

    /// <summary>The provider declined the automatic refund; the next resolution starts a new one (<see cref="RetryReversal"/>).</summary>
    public void FailReversal(Guid attemptId, string? reason, DateTimeOffset now)
    {
        var attempt = InFlight(attemptId, PaymentKind.Refund);
        if (!attempt.IsReversal)
        {
            throw new InvalidOperationException("The attempt is not an automatic reversal.");
        }

        attempt.Decline(reason, now);
    }

    /// <summary>The attendee cancels an order awaiting payment with no payment in flight; its tickets are available at once.</summary>
    public void Cancel(DateTimeOffset now)
    {
        if (EffectiveStatus(now) != OrderStatus.AwaitingPayment)
        {
            throw new DomainValidationException(Fields.OrderId, CancelNotAllowedMessage);
        }

        if (_payments.Exists(p => p.Kind == PaymentKind.Charge && p.IsInFlight))
        {
            throw new DomainConflictException(PaymentInProgressMessage);
        }

        Status = OrderStatus.Cancelled;
        CancelledAt = UtcMicroseconds(now);
        PaymentGraceEndsAt = null;
        Raise("cancelled", StatusAmountChanges(OrderStatus.AwaitingPayment, OrderStatus.Cancelled), bySystem: false);
        _pendingDomainEvents.Add(new OrderCancelled(CancelledAt.Value, Id, EventId, TicketTypeQuantities()));
    }

    /// <summary>
    /// Stores the expiry of an order that has effectively expired (<c>Expire</c>): the expiry time is the hold end, or
    /// the grace end when a payment kept the tickets longer. Audited by the system.
    /// </summary>
    public void Expire(DateTimeOffset now)
    {
        if (Status != OrderStatus.AwaitingPayment || EffectiveStatus(now) != OrderStatus.Expired)
        {
            throw new InvalidOperationException("Only an order awaiting payment whose hold has ended can be expired.");
        }

        var holdEnd = HoldExpiresAt!.Value;
        Status = OrderStatus.Expired;
        ExpiredAt = PaymentGraceEndsAt is { } grace && grace > holdEnd ? grace : holdEnd;
        Raise("expired", StatusAmountChanges(OrderStatus.AwaitingPayment, OrderStatus.Expired), bySystem: true);
        _pendingDomainEvents.Add(new OrderExpired(UtcMicroseconds(now), Id, EventId, TicketTypeQuantities()));
    }

    /// <summary>Stores the expiry when the order has effectively expired; returns whether it did.</summary>
    public bool ExpireIfDue(DateTimeOffset now)
    {
        if (Status != OrderStatus.AwaitingPayment || EffectiveStatus(now) != OrderStatus.Expired)
        {
            return false;
        }

        Expire(now);
        return true;
    }

    /// <summary>
    /// Starts a full refund (<c>StartRefund</c>): the order must be paid with no refund in flight. Returns the attempt, to
    /// be sent to the provider (or completed at once for a 0-total order, FR-331).
    /// </summary>
    public Payment StartRefund(string requestKey, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestKey);
        if (Status == OrderStatus.Refunded)
        {
            throw new DomainValidationException(Fields.OrderId, AlreadyRefundedMessage);
        }

        if (Status != OrderStatus.Paid)
        {
            throw new DomainValidationException(Fields.OrderId, RefundNotAllowedMessage);
        }

        if (_payments.Exists(p => p.Kind == PaymentKind.Refund && !p.IsReversal && p.IsInFlight))
        {
            throw new DomainConflictException(RefundInProgressMessage);
        }

        var charge = _payments.LastOrDefault(p => p.Kind == PaymentKind.Charge && p.Outcome == PaymentOutcome.Succeeded);
        var refund = Payment.Create(Id, PaymentKind.Refund, Total, Currency, requestKey, charge?.Id, now);
        _payments.Add(refund);
        return refund;
    }

    /// <summary>The provider did not answer a refund or reversal in time; resolved later by a lookup.</summary>
    public void MarkRefundUnknown(Guid attemptId, DateTimeOffset now)
    {
        _ = now;
        Attempt(attemptId, PaymentKind.Refund).MarkUnknown();
    }

    /// <summary>A lookup found no refund for this attempt (<see cref="Payment.NoRefundReason"/>).</summary>
    public void MarkRefundNotFound(Guid attemptId, DateTimeOffset now) =>
        InFlight(attemptId, PaymentKind.Refund).Fail(Payment.NoRefundReason, now);

    /// <summary>
    /// Retries a refund or reversal the provider has no record of, with the same provider key (<c>RestartRefund</c>): a
    /// refund of a paid order, or a reversal of an expired one, with no other refund in flight.
    /// </summary>
    public void RestartRefund(Guid attemptId, DateTimeOffset now)
    {
        var attempt = Attempt(attemptId, PaymentKind.Refund);
        if (!attempt.WasNotFound(Payment.NoRefundReason))
        {
            throw new InvalidOperationException("Only a refund the provider has no record of can be restarted.");
        }

        var expected = attempt.IsReversal ? OrderStatus.Expired : OrderStatus.Paid;
        if (Status != expected)
        {
            throw new DomainValidationException(Fields.OrderId, Status == OrderStatus.Refunded ? AlreadyRefundedMessage : RefundNotAllowedMessage);
        }

        if (_payments.Exists(p => p.Kind == PaymentKind.Refund && p.IsInFlight))
        {
            throw new DomainConflictException(RefundInProgressMessage);
        }

        attempt.Restart(now);
    }

    /// <summary>The provider refunded the order: refunded, every ticket void, the tickets available again (<c>CompleteRefund</c>).</summary>
    public void CompleteRefund(Guid attemptId, string? providerReference, DateTimeOffset now)
    {
        var attempt = OwnRefund(attemptId);
        attempt.Succeed(providerReference, now);
        Status = OrderStatus.Refunded;
        RefundedAt = UtcMicroseconds(now);
        foreach (var ticket in _tickets)
        {
            ticket.Void();
        }

        Raise(
            "refunded",
            [
                StatusChange(OrderStatus.Paid, OrderStatus.Refunded),
                new AuditChange(Fields.Amount, null, Text(attempt.Amount)),
                new AuditChange(Fields.Currency, null, attempt.Currency),
                new AuditChange(Fields.ProviderReference, null, attempt.ProviderReference),
            ],
            bySystem: false);
        _pendingDomainEvents.Add(new OrderRefunded(RefundedAt.Value, Id, EventId, TicketTypeQuantities()));
    }

    /// <summary>The provider declined the refund: the order stays paid with valid tickets (<c>FailRefund</c>).</summary>
    public void FailRefund(Guid attemptId, string? reason, DateTimeOffset now) => OwnRefund(attemptId).Decline(reason, now);

    /// <summary>The 400 message for paying an order in <paramref name="status"/>.</summary>
    public static string CannotBePaidMessage(OrderStatus status) => $"This order can't be paid because it is {status switch
    {
        OrderStatus.Paid => "paid",
        OrderStatus.Cancelled => "cancelled",
        OrderStatus.Refunded => "refunded",
        _ => "expired",
    }}.";

    /// <summary>The 400 message once the decline limit is reached.</summary>
    public static string TooManyDeclinesMessage(int maxDeclinedPayments) =>
        $"This order had {maxDeclinedPayments} declined payments; place a new order.";

    private static bool IsOnSale(TicketType ticketType, DateTimeOffset at) =>
        (ticketType.SalesStartsAt is null || ticketType.SalesStartsAt <= at)
        && (ticketType.SalesEndsAt is null || at < ticketType.SalesEndsAt);

    private static (string Name, string Email) ValidateFields(IReadOnlyList<OrderLineRequest> lines, string buyerName, string buyerEmail, int maxTickets)
    {
        if (lines is null || lines.Count is < 1 or > MaxLines)
        {
            throw new DomainValidationException(Fields.Lines, LinesCountMessage);
        }

        var seen = new HashSet<Guid>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Quantity < 1)
            {
                throw new DomainValidationException(Fields.LineQuantity(i), QuantityMessage);
            }

            if (!seen.Add(lines[i].TicketTypeId))
            {
                throw new DomainValidationException(Fields.LineTicketTypeId(i), DuplicateTicketTypeMessage);
            }
        }

        if (lines.Sum(l => (long)l.Quantity) > maxTickets)
        {
            throw new DomainValidationException(Fields.Lines, MaxTicketsMessage(maxTickets));
        }

        var name = buyerName?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            throw new DomainValidationException(Fields.BuyerName, BuyerNameRequiredMessage);
        }

        if (name.Length > BuyerNameMaxLength)
        {
            throw new DomainValidationException(Fields.BuyerName, $"Buyer name must be at most {BuyerNameMaxLength} characters.");
        }

        if (!IsValidEmail(buyerEmail))
        {
            throw new DomainValidationException(Fields.BuyerEmail, BuyerEmailMessage);
        }

        return (name, buyerEmail.Trim());
    }

    /// <summary>The message when an order asks for more than <paramref name="maxTickets"/> tickets.</summary>
    public static string MaxTicketsMessage(int maxTickets) => $"An order can have at most {maxTickets} tickets.";

    private void EnsurePayable(DateTimeOffset now, int maxDeclinedPayments)
    {
        var effective = EffectiveStatus(now);
        if (effective != OrderStatus.AwaitingPayment)
        {
            throw new DomainValidationException(Fields.OrderId, CannotBePaidMessage(effective));
        }

        if (_payments.Exists(p => p.Kind == PaymentKind.Charge && p.IsInFlight))
        {
            throw new DomainConflictException(PaymentInProgressMessage);
        }

        if (HoldExpiresAt <= UtcMicroseconds(now))
        {
            throw new DomainValidationException(Fields.OrderId, CannotBePaidMessage(OrderStatus.Expired));
        }

        if (DeclinedPaymentCount >= maxDeclinedPayments)
        {
            throw new DomainValidationException(Fields.OrderId, TooManyDeclinesMessage(maxDeclinedPayments));
        }
    }

    private void IssueTickets(Func<string> nextCode)
    {
        foreach (var line in _lines)
        {
            for (var n = 0; n < line.Quantity; n++)
            {
                _tickets.Add(Ticket.Create(Id, EventId, line.Id, nextCode()));
            }
        }
    }

    private Payment AddReversal(Payment charge, DateTimeOffset now)
    {
        var reversal = Payment.Create(Id, PaymentKind.Refund, charge.Amount, charge.Currency, requestKey: null, charge.Id, now);
        _payments.Add(reversal);
        return reversal;
    }

    private Payment Attempt(Guid attemptId, PaymentKind kind)
    {
        var attempt = FindPayment(attemptId) ?? throw new InvalidOperationException($"The order has no payment attempt {attemptId}.");
        return attempt.Kind == kind ? attempt : throw new InvalidOperationException($"Payment attempt {attemptId} is not a {kind}.");
    }

    private Payment InFlight(Guid attemptId, PaymentKind kind)
    {
        var attempt = Attempt(attemptId, kind);
        return attempt.IsInFlight ? attempt : throw new InvalidOperationException($"Payment attempt {attemptId} is already {attempt.Outcome}.");
    }

    private Payment OwnRefund(Guid attemptId)
    {
        var attempt = InFlight(attemptId, PaymentKind.Refund);
        if (attempt.IsReversal || Status != OrderStatus.Paid)
        {
            throw new InvalidOperationException("Only a refund of a paid order can be completed or declined.");
        }

        return attempt;
    }

    private List<AuditChange> PlacedChanges() =>
    [
        new(Fields.Status, null, OrderEnumText.ToApi(Status)),
        new(Fields.Total, null, Text(Total)),
        new(Fields.Currency, null, Currency),
        new(Fields.TicketCount, null, TicketCount.ToString(CultureInfo.InvariantCulture)),
        new(Fields.EventId, null, EventId.ToString()),
    ];

    private List<AuditChange> PaidChanges(OrderStatus? oldStatus, string? providerReference) =>
    [
        new(Fields.Status, oldStatus is { } old ? OrderEnumText.ToApi(old) : null, OrderEnumText.ToApi(OrderStatus.Paid)),
        new(Fields.Amount, null, Text(Total)),
        new(Fields.Currency, null, Currency),
        new(Fields.ProviderReference, null, providerReference),
    ];

    /// <summary>A status change that also names the order total and currency, as FR-325 asks of every order record.</summary>
    private List<AuditChange> StatusAmountChanges(OrderStatus from, OrderStatus to) =>
    [
        StatusChange(from, to),
        new(Fields.Amount, null, Text(Total)),
        new(Fields.Currency, null, Currency),
    ];

    private static AuditChange StatusChange(OrderStatus from, OrderStatus to) =>
        new(Fields.Status, OrderEnumText.ToApi(from), OrderEnumText.ToApi(to));

    private static string Text(decimal amount) => amount.ToString(CultureInfo.InvariantCulture);

    /// <summary>The ticket types and quantities of the lines; a line whose ticket type was deleted since has none to name.</summary>
    private List<TicketTypeQuantity> TicketTypeQuantities() =>
        [.. _lines.Where(l => l.TicketTypeId is not null).Select(l => new TicketTypeQuantity(l.TicketTypeId!.Value, l.Quantity))];

    private void Raise(string verb, IReadOnlyList<AuditChange> changes, bool bySystem) =>
        _pendingAuditEntries.Add(new PendingAuditEntry($"{ItemType}.{verb}", changes, bySystem));

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    /// <summary>camelCase field names, matching the API's error keys and audit change fields.</summary>
    public static class Fields
    {
        public const string OrderId = "orderId";
        public const string EventId = "eventId";
        public const string Lines = "lines";
        public const string BuyerName = "buyerName";
        public const string BuyerEmail = "buyerEmail";
        public const string Status = "status";
        public const string Total = "total";
        public const string Currency = "currency";
        public const string TicketCount = "ticketCount";
        public const string Amount = "amount";
        public const string ProviderReference = "providerReference";
        public const string PaymentToken = "paymentToken";

        public static string LineTicketTypeId(int index) => $"lines[{index}].ticketTypeId";

        public static string LineQuantity(int index) => $"lines[{index}].quantity";
    }
}

/// <summary>One requested line of a new order: a ticket type and how many admissions of it.</summary>
public sealed record OrderLineRequest(Guid TicketTypeId, int Quantity);
