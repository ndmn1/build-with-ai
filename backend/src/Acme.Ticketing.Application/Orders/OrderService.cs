using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.Reference;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Orders;

/// <summary>The attendee's order use cases (<c>/api/v1/me/orders</c>). Every method forwards its <see cref="CancellationToken"/>.</summary>
public interface IOrderService
{
    Task<OrderResponse> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken);

    Task<OrderResponse> GetMyAsync(Guid orderId, CancellationToken cancellationToken);

    Task<PagedResult<OrderSummaryResponse>> ListMyAsync(int page, int pageSize, CancellationToken cancellationToken);

    Task<OrderResponse> PayAsync(PayOrderCommand command, CancellationToken cancellationToken);

    Task<OrderResponse> CancelAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>
    /// Settles every unknown or stale pending payment attempt of the order with the provider (data-model.md "Resolution",
    /// research R59, R60): charges, refunds and automatic reversals. <paramref name="attendeeId"/> limits it to that
    /// attendee's order; organizer operations pass <see langword="null"/>. An unreachable provider leaves the attempt as it
    /// is. Feature 005's worker calls the same method.
    /// </summary>
    Task ResolvePendingPaymentAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken);
}

/// <summary>
/// Place, pay, cancel and read one's own orders (plan.md "Key design notes"). Placing locks the event <c>FOR SHARE</c>, then
/// the ticket types in ID order, then counts sold and held tickets from orders, so no ticket is ever sold twice and a lost
/// race gets the "not enough tickets" error (research R55). Paying runs in three steps: start (committed), the provider call
/// outside any transaction with the attempt's own provider key, then the outcome (research R59). The attendee is always the
/// current user, so another attendee's order is not found.
/// </summary>
public sealed class OrderService(
    IOrderRepository orders,
    IEventRepository events,
    ITicketTypeRepository ticketTypes,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    ITicketCodeGenerator codes,
    IPaymentGateway gateway,
    IApplicationStopping stopping,
    IOptions<OrdersOptions> ordersOptions,
    IOptions<IdempotencyOptions> idempotencyOptions,
    TimeProvider clock) : IOrderService
{
    public const string TokenRejectedMessage = "The payment token was rejected by the payment provider.";

    public const string DefaultDeclineReason = "The payment was declined.";

    public const string DefaultRefundDeclineReason = "The refund was declined.";

    private const string Resource = "order";

    private OrdersOptions Options => ordersOptions.Value;

    public async Task<OrderResponse> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var attendeeId = currentUser.UserId;
        var now = clock.GetUtcNow();

        // Defence in depth behind the idempotency claim: an order already placed with this key is the answer (R57).
        var placedAfter = now.AddHours(-idempotencyOptions.Value.RetentionHours);
        if (await orders.FindByRequestKeyAsync(attendeeId, command.RequestKey, placedAfter, cancellationToken) is { } existingId)
        {
            return await DetailAsync(existingId, attendeeId, cancellationToken);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await unitOfWork.ExecuteInTransactionAsync(ct => PlaceInTransactionAsync(command, attendeeId, ct), cancellationToken);
            }
            catch (TicketCodeCollisionException) when (attempt < 2)
            {
                unitOfWork.DiscardChanges();
            }
        }
    }

    public async Task<OrderResponse> GetMyAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var attendeeId = currentUser.UserId;
        var detail = await orders.GetDetailAsync(orderId, attendeeId, cancellationToken) ?? throw NotFoundException.For(Resource, orderId);
        if (NeedsResolution(detail.Order))
        {
            await ResolvePendingPaymentAsync(orderId, attendeeId, cancellationToken);
            detail = await orders.GetDetailAsync(orderId, attendeeId, cancellationToken) ?? throw NotFoundException.For(Resource, orderId);
        }

        return detail.ToResponse(clock.GetUtcNow());
    }

    public async Task<PagedResult<OrderSummaryResponse>> ListMyAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var (items, total) = await orders.SearchMineAsync(new ListMyOrdersQuery(currentUser.UserId, page, pageSize), cancellationToken);
        var now = clock.GetUtcNow();
        return new PagedResult<OrderSummaryResponse>([.. items.Select(i => i.ToResponse(now))], page, pageSize, total);
    }

    /// <summary>
    /// Step 1 (transaction): event <c>FOR SHARE</c> → order <c>FOR UPDATE</c> → store an expiry if due (then 400) → continue
    /// the attempt of this request key, or start one. Step 2: the provider charge with the attempt ID as its key, outside
    /// any transaction and not cancelled by the client. Step 3 (transaction): record the outcome; a charge that succeeded
    /// after the grace period ended is reversed at once (research R59).
    /// </summary>
    public async Task<OrderResponse> PayAsync(PayOrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var attendeeId = currentUser.UserId;
        var detail = await orders.GetDetailAsync(command.OrderId, attendeeId, cancellationToken)
            ?? throw NotFoundException.For(Resource, command.OrderId);
        if (NeedsResolution(detail.Order))
        {
            await ResolvePendingPaymentAsync(command.OrderId, attendeeId, cancellationToken);
        }

        var start = await unitOfWork.ExecuteInTransactionAsync(ct => StartPaymentAsync(command, detail.Order.EventId, attendeeId, ct), cancellationToken);
        switch (start)
        {
            case PayStart.Refused refused:
                throw refused.Error;
            case PayStart.AlreadyPaid:
                return await DetailAsync(command.OrderId, attendeeId, cancellationToken);
        }

        var charge = (PayStart.Charge)start;
        var token = stopping.Token;
        GatewayResult? result;
        try
        {
            result = await gateway.ChargeAsync(
                new ChargeRequest(charge.ProviderKey, charge.AmountMinorUnits, charge.Currency, command.PaymentToken, command.OrderId),
                token);
        }
        catch (PaymentProviderUnavailableException)
        {
            result = null;
        }

        var finish = await unitOfWork.ExecuteInTransactionAsync(ct => FinishPaymentAsync(command.OrderId, attendeeId, charge.AttemptId, result, ct), token);
        if (finish.Reversal is { } reversalId)
        {
            await SendReversalAsync(command.OrderId, reversalId, token);
        }

        if (finish.Error is { } error)
        {
            throw error;
        }

        return await DetailAsync(command.OrderId, attendeeId, cancellationToken);
    }

    public async Task<OrderResponse> CancelAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var attendeeId = currentUser.UserId;
        var detail = await orders.GetDetailAsync(orderId, attendeeId, cancellationToken) ?? throw NotFoundException.For(Resource, orderId);
        if (NeedsResolution(detail.Order))
        {
            await ResolvePendingPaymentAsync(orderId, attendeeId, cancellationToken);
        }

        var expired = await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var order = await LockAndLoadAsync(orderId, attendeeId, ct);
                var now = clock.GetUtcNow();
                if (order.ExpireIfDue(now))
                {
                    await unitOfWork.SaveChangesAsync(ct);
                    return true;
                }

                order.Cancel(now);
                await unitOfWork.SaveChangesAsync(ct);
                return false;
            },
            cancellationToken);

        if (expired)
        {
            throw new DomainValidationException(Order.Fields.OrderId, Order.CancelNotAllowedMessage);
        }

        return await DetailAsync(orderId, attendeeId, cancellationToken);
    }

    public async Task ResolvePendingPaymentAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken)
    {
        var detail = await orders.GetDetailAsync(orderId, attendeeId, cancellationToken);
        if (detail is null)
        {
            return;
        }

        var staleBefore = clock.GetUtcNow().AddSeconds(-Options.StalePaymentSeconds);
        var attempts = detail.Order.AttemptsToResolve(staleBefore);
        if (attempts.Count == 0)
        {
            return;
        }

        var token = stopping.Token;
        var lookups = new List<(Guid AttemptId, GatewayResult Result)>(attempts.Count);
        foreach (var attempt in attempts)
        {
            try
            {
                var result = attempt.Kind == PaymentKind.Charge
                    ? await gateway.GetChargeAsync(attempt.ProviderKey, token)
                    : await gateway.GetRefundAsync(attempt.ProviderKey, token);
                lookups.Add((attempt.Id, result));
            }
            catch (PaymentProviderUnavailableException)
            {
                // Still unknown: left as is, and the read still answers (contracts/my-orders-api.md "Get").
            }
        }

        if (lookups.Count == 0)
        {
            return;
        }

        var toSend = await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (!await orders.LockAsync(orderId, attendeeId, ct))
                {
                    return new List<Guid>();
                }

                var order = await orders.GetForChangeAsync(orderId, ct) ?? throw NotFoundException.For(Resource, orderId);
                var now = clock.GetUtcNow();
                var reversals = new List<Guid>();
                foreach (var (attemptId, result) in lookups)
                {
                    if (order.FindPayment(attemptId) is { IsInFlight: true } attempt)
                    {
                        Apply(order, attempt, result, now, reversals);
                    }
                }

                order.ExpireIfDue(now);
                await unitOfWork.SaveChangesAsync(ct);
                return reversals;
            },
            token);

        foreach (var reversalId in toSend)
        {
            await SendReversalAsync(orderId, reversalId, token);
        }
    }

    private async Task<OrderResponse> PlaceInTransactionAsync(PlaceOrderCommand command, string attendeeId, CancellationToken ct)
    {
        if (await events.LockAsync(command.EventId, forShare: true, ct) is null)
        {
            throw new DomainValidationException(Order.Fields.EventId, Order.NotOnSaleMessage);
        }

        var ids = command.Lines.Select(l => l.TicketTypeId).Distinct().Order().ToList();
        await ticketTypes.LockAsync(ids, ct);

        var owner = await events.GetForChangeAsync(command.EventId, ct)
            ?? throw new DomainValidationException(Order.Fields.EventId, Order.NotOnSaleMessage);
        var now = clock.GetUtcNow();
        var counts = await orders.GetTicketCountsAsync(ids, now, ct);
        var order = Order.Place(
            owner,
            [.. command.Lines.Select(l => new OrderLineRequest(l.TicketTypeId, l.Quantity))],
            command.BuyerName,
            command.BuyerEmail,
            attendeeId,
            command.RequestKey,
            counts,
            now,
            Options.HoldMinutes,
            Options.MaxTicketsPerOrder,
            codes.NewCode);
        orders.Add(order);
        await unitOfWork.SaveChangesAsync(ct);
        return new OrderDetail(order, owner.Title).ToResponse(now);
    }

    private async Task<PayStart> StartPaymentAsync(PayOrderCommand command, Guid eventId, string attendeeId, CancellationToken ct)
    {
        var eventLock = await events.LockAsync(eventId, forShare: true, ct);
        var order = await LockAndLoadAsync(command.OrderId, attendeeId, ct);
        var now = clock.GetUtcNow();

        if (order.ExpireIfDue(now))
        {
            await unitOfWork.SaveChangesAsync(ct);
            return new PayStart.Refused(new DomainValidationException(Order.Fields.OrderId, Order.CannotBePaidMessage(OrderStatus.Expired)));
        }

        var existing = order.FindCharge(command.RequestKey);
        if (existing is { Outcome: PaymentOutcome.Succeeded })
        {
            return new PayStart.AlreadyPaid();
        }

        if (existing is { Outcome: PaymentOutcome.Failed } && !existing.WasNotFound(Payment.NoChargeReason))
        {
            return new PayStart.Refused(new DomainValidationException(Order.Fields.PaymentToken, existing.DeclineReason ?? TokenRejectedMessage));
        }

        if (eventLock is null)
        {
            var effective = order.EffectiveStatus(now);
            return new PayStart.Refused(new DomainValidationException(
                Order.Fields.OrderId,
                effective == OrderStatus.AwaitingPayment ? Order.EventDeletedMessage : Order.CannotBePaidMessage(effective)));
        }

        Payment attempt;
        if (existing is null)
        {
            attempt = order.StartPayment(command.RequestKey, now, Options.PaymentGraceMinutes, Options.MaxDeclinedPayments);
        }
        else
        {
            if (!existing.IsInFlight)
            {
                order.RestartPayment(existing.Id, now, Options.PaymentGraceMinutes);
            }

            attempt = existing;
        }

        await unitOfWork.SaveChangesAsync(ct);
        return new PayStart.Charge(attempt.Id, attempt.ProviderKey, CurrencyCodes.ToMinorUnits(attempt.Amount, attempt.Currency), attempt.Currency);
    }

    private async Task<PayFinish> FinishPaymentAsync(Guid orderId, string attendeeId, Guid attemptId, GatewayResult? result, CancellationToken ct)
    {
        var order = await LockAndLoadAsync(orderId, attendeeId, ct);
        var now = clock.GetUtcNow();
        var attempt = order.FindPayment(attemptId);
        if (attempt is not { IsInFlight: true })
        {
            // Settled meanwhile by a resolution; answer with the order as it is now.
            return new PayFinish(null, null);
        }

        Exception? error = null;
        Guid? reversal = null;
        switch (result?.Outcome)
        {
            case GatewayOutcome.Succeeded when order.EffectiveStatus(now) == OrderStatus.AwaitingPayment:
                order.CompletePayment(attemptId, result.Reference, now, codes.NewCode);
                break;
            case GatewayOutcome.Succeeded:
                reversal = order.ReverseLateCharge(attemptId, result.Reference, now).Id;
                error = new DomainValidationException(Order.Fields.OrderId, Order.ExpiredDuringPaymentMessage);
                break;
            case GatewayOutcome.Declined:
                order.DeclinePayment(attemptId, result.Reason ?? DefaultDeclineReason, now);
                error = new PaymentDeclinedException(attempt.DeclineReason ?? DefaultDeclineReason, order.DeclinedPaymentCount, order.HoldExpiresAt);
                break;
            case GatewayOutcome.Rejected:
                order.RejectPayment(attemptId, TokenRejectedMessage, now);
                error = new DomainValidationException(Order.Fields.PaymentToken, TokenRejectedMessage);
                break;
            default:
                if (attempt.Outcome == PaymentOutcome.Pending)
                {
                    order.MarkPaymentUnknown(attemptId, now);
                }

                error = new PaymentUnavailableException();
                break;
        }

        await unitOfWork.SaveChangesAsync(ct);
        return new PayFinish(error, reversal);
    }

    /// <summary>Applies one lookup result (data-model.md "Resolution"); new reversals to send are added to <paramref name="reversals"/>.</summary>
    private void Apply(Order order, Payment attempt, GatewayResult result, DateTimeOffset now, List<Guid> reversals)
    {
        if (attempt.Kind == PaymentKind.Charge)
        {
            switch (result.Outcome)
            {
                case GatewayOutcome.Succeeded when order.EffectiveStatus(now) == OrderStatus.AwaitingPayment:
                    order.CompletePayment(attempt.Id, result.Reference, now, codes.NewCode);
                    break;
                case GatewayOutcome.Succeeded:
                    reversals.Add(order.ReverseLateCharge(attempt.Id, result.Reference, now).Id);
                    break;
                case GatewayOutcome.Declined:
                    order.DeclinePayment(attempt.Id, result.Reason ?? DefaultDeclineReason, now);
                    break;
                case GatewayOutcome.Rejected:
                    order.RejectPayment(attempt.Id, result.Reason ?? TokenRejectedMessage, now);
                    break;
                case GatewayOutcome.NotFound:
                default:
                    order.RejectPayment(attempt.Id, Payment.NoChargeReason, now);
                    break;
            }

            return;
        }

        if (attempt.IsReversal)
        {
            switch (result.Outcome)
            {
                case GatewayOutcome.Succeeded:
                    order.CompleteReversal(attempt.Id, result.Reference, now);
                    break;
                case GatewayOutcome.Declined:
                case GatewayOutcome.Rejected:
                    order.FailReversal(attempt.Id, result.Reason ?? DefaultRefundDeclineReason, now);
                    reversals.Add(order.RetryReversal(attempt.ChargePaymentId!.Value, now).Id);
                    break;
                case GatewayOutcome.NotFound:
                default:
                    order.MarkRefundNotFound(attempt.Id, now);
                    order.RestartRefund(attempt.Id, now);
                    reversals.Add(attempt.Id);
                    break;
            }

            return;
        }

        switch (result.Outcome)
        {
            case GatewayOutcome.Succeeded when order.Status == OrderStatus.Paid:
                order.CompleteRefund(attempt.Id, result.Reference, now);
                break;
            case GatewayOutcome.Declined or GatewayOutcome.Rejected when order.Status == OrderStatus.Paid:
                order.FailRefund(attempt.Id, result.Reason ?? DefaultRefundDeclineReason, now);
                break;
            case GatewayOutcome.NotFound:
                order.MarkRefundNotFound(attempt.Id, now);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Sends one automatic reversal to the provider, outside any transaction, then records its outcome; an unreachable
    /// provider leaves it unknown for the next resolution.
    /// </summary>
    private async Task SendReversalAsync(Guid orderId, Guid reversalId, CancellationToken token)
    {
        var detail = await orders.GetDetailAsync(orderId, attendeeId: null, token);
        if (detail?.Order.FindPayment(reversalId) is not { IsInFlight: true } reversal)
        {
            return;
        }

        var charge = reversal.ChargePaymentId is { } chargeId ? detail.Order.FindPayment(chargeId) : null;
        GatewayResult? result;
        try
        {
            result = await gateway.RefundAsync(
                new RefundRequest(reversal.ProviderKey, charge?.ProviderReference, CurrencyCodes.ToMinorUnits(reversal.Amount, reversal.Currency), reversal.Currency, orderId),
                token);
        }
        catch (PaymentProviderUnavailableException)
        {
            result = null;
        }

        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (!await orders.LockAsync(orderId, attendeeId: null, ct))
                {
                    return;
                }

                var order = await orders.GetForChangeAsync(orderId, ct) ?? throw NotFoundException.For(Resource, orderId);
                if (order.FindPayment(reversalId) is not { IsInFlight: true } attempt)
                {
                    return;
                }

                var now = clock.GetUtcNow();
                switch (result?.Outcome)
                {
                    case GatewayOutcome.Succeeded:
                        order.CompleteReversal(reversalId, result.Reference, now);
                        break;
                    case GatewayOutcome.Declined or GatewayOutcome.Rejected:
                        order.FailReversal(reversalId, result.Reason ?? DefaultRefundDeclineReason, now);
                        break;
                    default:
                        if (attempt.Outcome == PaymentOutcome.Pending)
                        {
                            order.MarkRefundUnknown(reversalId, now);
                        }

                        break;
                }

                await unitOfWork.SaveChangesAsync(ct);
            },
            token);
    }

    private bool NeedsResolution(Order order) =>
        order.AttemptsToResolve(clock.GetUtcNow().AddSeconds(-Options.StalePaymentSeconds)).Count > 0;

    private async Task<Order> LockAndLoadAsync(Guid orderId, string attendeeId, CancellationToken ct)
    {
        if (!await orders.LockAsync(orderId, attendeeId, ct))
        {
            throw NotFoundException.For(Resource, orderId);
        }

        return await orders.GetForChangeAsync(orderId, ct) ?? throw NotFoundException.For(Resource, orderId);
    }

    private async Task<OrderResponse> DetailAsync(Guid orderId, string attendeeId, CancellationToken cancellationToken)
    {
        var detail = await orders.GetDetailAsync(orderId, attendeeId, cancellationToken) ?? throw NotFoundException.For(Resource, orderId);
        return detail.ToResponse(clock.GetUtcNow());
    }

    internal abstract record PayStart
    {
        internal sealed record Charge(Guid AttemptId, string ProviderKey, long AmountMinorUnits, string Currency) : PayStart;

        internal sealed record AlreadyPaid : PayStart;

        internal sealed record Refused(Exception Error) : PayStart;
    }

    internal sealed record PayFinish(Exception? Error, Guid? Reversal);
}
