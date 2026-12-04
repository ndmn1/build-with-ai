using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.Reference;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Orders;

/// <summary>
/// Settlement of unknown payment outcomes and of due expiries, moved out of <see cref="OrderService"/> unchanged in
/// behaviour (research R71). Looks the attempt up with the provider outside any transaction, then applies the result
/// under the order's <c>FOR UPDATE</c> lock, re-reading what is still in flight, so a request and a job that meet on one
/// order apply it once (FR-405).
/// </summary>
public sealed class OrderSettlement(
    IOrderRepository orders,
    IUnitOfWork unitOfWork,
    ITicketCodeGenerator codes,
    IPaymentGateway gateway,
    IApplicationStopping stopping,
    IOptions<OrdersOptions> ordersOptions,
    TimeProvider clock) : IOrderSettlement
{
    private const string Resource = "order";

    private OrdersOptions Options => ordersOptions.Value;

    public async Task<SettlementResult> ResolvePendingPaymentAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken)
    {
        var detail = await orders.GetDetailAsync(orderId, attendeeId, cancellationToken);
        if (detail is null)
        {
            return SettlementResult.NothingToDo;
        }

        var staleBefore = clock.GetUtcNow().AddSeconds(-Options.StalePaymentSeconds);
        var attempts = detail.Order.AttemptsToResolve(staleBefore);
        if (attempts.Count == 0)
        {
            return SettlementResult.NothingToDo;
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
            return SettlementResult.ProviderUnreachable;
        }

        var (toSend, changed) = await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (!await orders.LockAsync(orderId, attendeeId, ct))
                {
                    return (new List<Guid>(), false);
                }

                var order = await orders.GetForChangeAsync(orderId, ct) ?? throw NotFoundException.For(Resource, orderId);
                var now = clock.GetUtcNow();
                var reversals = new List<Guid>();
                var applied = false;
                foreach (var (attemptId, result) in lookups)
                {
                    if (order.FindPayment(attemptId) is { IsInFlight: true } attempt)
                    {
                        Apply(order, attempt, result, now, reversals);
                        applied = true;
                    }
                }

                applied |= order.ExpireIfDue(now);
                await unitOfWork.SaveChangesAsync(ct);
                return (reversals, applied);
            },
            token);

        foreach (var reversalId in toSend)
        {
            await SendReversalAsync(orderId, reversalId, token);
        }

        return changed ? SettlementResult.Changed : SettlementResult.NothingToDo;
    }

    public async Task<SettlementResult> ExpireAsync(Guid orderId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        return await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (!await orders.LockAsync(orderId, attendeeId: null, ct))
                {
                    return SettlementResult.NothingToDo;
                }

                var order = await orders.GetForChangeAsync(orderId, ct) ?? throw NotFoundException.For(Resource, orderId);
                if (!order.ExpireIfDue(now))
                {
                    return SettlementResult.NothingToDo;
                }

                await unitOfWork.SaveChangesAsync(ct);
                return SettlementResult.Changed;
            },
            cancellationToken);
    }

    /// <summary>
    /// Sends one automatic reversal to the provider, outside any transaction, then records its outcome; an unreachable
    /// provider leaves it unknown for the next resolution.
    /// </summary>
    public async Task SendReversalAsync(Guid orderId, Guid reversalId, CancellationToken cancellationToken)
    {
        var token = cancellationToken;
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
                        order.FailReversal(reversalId, result.Reason ?? OrderService.DefaultRefundDeclineReason, now);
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
                    order.DeclinePayment(attempt.Id, result.Reason ?? OrderService.DefaultDeclineReason, now);
                    break;
                case GatewayOutcome.Rejected:
                    order.RejectPayment(attempt.Id, result.Reason ?? OrderService.TokenRejectedMessage, now);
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
                    order.FailReversal(attempt.Id, result.Reason ?? OrderService.DefaultRefundDeclineReason, now);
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
                order.FailRefund(attempt.Id, result.Reason ?? OrderService.DefaultRefundDeclineReason, now);
                break;
            case GatewayOutcome.NotFound:
                order.MarkRefundNotFound(attempt.Id, now);
                break;
            default:
                break;
        }
    }
}
