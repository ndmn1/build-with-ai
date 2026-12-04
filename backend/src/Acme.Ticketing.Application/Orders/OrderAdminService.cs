using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.Reference;

namespace Acme.Ticketing.Application.Orders;

/// <summary>The organizer's order use cases (<c>/api/v1/orders</c>). Every method forwards its <see cref="CancellationToken"/>.</summary>
public interface IOrderAdminService
{
    Task<PagedResult<AdminOrderSummaryResponse>> ListAsync(ListOrdersQuery query, CancellationToken cancellationToken);

    Task<AdminOrderResponse> GetAsync(Guid orderId, CancellationToken cancellationToken);

    Task<AdminOrderResponse> RefundAsync(Guid orderId, string requestKey, CancellationToken cancellationToken);
}

/// <summary>
/// Every order of the current organizer, whoever placed it. A full refund runs in three steps like a payment (research
/// R60): start (committed, refused while another refund is in flight), the provider refund outside any transaction with
/// the attempt's own provider key, then the outcome. A 0-total order is refunded without calling the provider (FR-331).
/// </summary>
public sealed class OrderAdminService(
    IOrderRepository orders,
    IOrderService orderService,
    IUnitOfWork unitOfWork,
    IPaymentGateway gateway,
    IApplicationStopping stopping,
    TimeProvider clock) : IOrderAdminService
{
    private const string Resource = "order";

    public async Task<PagedResult<AdminOrderSummaryResponse>> ListAsync(ListOrdersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var now = clock.GetUtcNow();
        var (items, total) = await orders.SearchAsync(query, now, cancellationToken);
        return new PagedResult<AdminOrderSummaryResponse>([.. items.Select(i => i.ToAdminResponse(now))], query.Page, query.PageSize, total);
    }

    public async Task<AdminOrderResponse> GetAsync(Guid orderId, CancellationToken cancellationToken)
    {
        await orderService.ResolvePendingPaymentAsync(orderId, attendeeId: null, cancellationToken);
        return await DetailAsync(orderId, cancellationToken);
    }

    public async Task<AdminOrderResponse> RefundAsync(Guid orderId, string requestKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestKey);
        if (await orders.GetDetailAsync(orderId, attendeeId: null, cancellationToken) is null)
        {
            throw NotFoundException.For(Resource, orderId);
        }

        await orderService.ResolvePendingPaymentAsync(orderId, attendeeId: null, cancellationToken);

        var start = await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var order = await LockAndLoadAsync(orderId, ct);
                var now = clock.GetUtcNow();
                var existing = order.FindRefund(requestKey);
                if (existing is { Outcome: PaymentOutcome.Succeeded })
                {
                    return null;
                }

                Payment attempt;
                if (existing is null || (!existing.IsInFlight && !existing.WasNotFound(Payment.NoRefundReason)))
                {
                    attempt = order.StartRefund(requestKey, now);
                }
                else
                {
                    if (!existing.IsInFlight)
                    {
                        order.RestartRefund(existing.Id, now);
                    }

                    attempt = existing;
                }

                if (attempt.Amount == 0)
                {
                    order.CompleteRefund(attempt.Id, providerReference: null, now);
                    await unitOfWork.SaveChangesAsync(ct);
                    return null;
                }

                var charge = attempt.ChargePaymentId is { } chargeId ? order.FindPayment(chargeId) : null;
                await unitOfWork.SaveChangesAsync(ct);
                return new RefundStart(
                    attempt.Id,
                    new RefundRequest(
                        attempt.ProviderKey,
                        charge?.ProviderReference,
                        CurrencyCodes.ToMinorUnits(attempt.Amount, attempt.Currency),
                        attempt.Currency,
                        orderId));
            },
            cancellationToken);

        if (start is null)
        {
            return await DetailAsync(orderId, cancellationToken);
        }

        var token = stopping.Token;
        GatewayResult? result;
        try
        {
            result = await gateway.RefundAsync(start.Request, token);
        }
        catch (PaymentProviderUnavailableException)
        {
            result = null;
        }

        var error = await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var order = await LockAndLoadAsync(orderId, ct);
                if (order.FindPayment(start.AttemptId) is not { IsInFlight: true } attempt)
                {
                    return null;
                }

                var now = clock.GetUtcNow();
                Exception? failure = null;
                switch (result?.Outcome)
                {
                    case GatewayOutcome.Succeeded:
                        order.CompleteRefund(attempt.Id, result.Reference, now);
                        break;
                    case GatewayOutcome.Declined or GatewayOutcome.Rejected:
                        var reason = result.Reason ?? OrderService.DefaultRefundDeclineReason;
                        order.FailRefund(attempt.Id, reason, now);
                        failure = new RefundDeclinedException(attempt.DeclineReason ?? reason);
                        break;
                    default:
                        if (attempt.Outcome == PaymentOutcome.Pending)
                        {
                            order.MarkRefundUnknown(attempt.Id, now);
                        }

                        failure = new PaymentUnavailableException();
                        break;
                }

                await unitOfWork.SaveChangesAsync(ct);
                return failure;
            },
            token);

        if (error is not null)
        {
            throw error;
        }

        return await DetailAsync(orderId, cancellationToken);
    }

    private async Task<Order> LockAndLoadAsync(Guid orderId, CancellationToken ct)
    {
        if (!await orders.LockAsync(orderId, attendeeId: null, ct))
        {
            throw NotFoundException.For(Resource, orderId);
        }

        return await orders.GetForChangeAsync(orderId, ct) ?? throw NotFoundException.For(Resource, orderId);
    }

    private async Task<AdminOrderResponse> DetailAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var detail = await orders.GetDetailAsync(orderId, attendeeId: null, cancellationToken) ?? throw NotFoundException.For(Resource, orderId);
        return detail.ToAdminResponse(clock.GetUtcNow());
    }

    internal sealed record RefundStart(Guid AttemptId, RefundRequest Request);
}
