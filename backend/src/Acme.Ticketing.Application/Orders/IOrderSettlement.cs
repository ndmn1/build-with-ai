namespace Acme.Ticketing.Application.Orders;

/// <summary>What one settlement visit did to an order (research R71): a job counts it as changed or skipped.</summary>
public enum SettlementResult
{
    /// <summary>The order was changed and saved.</summary>
    Changed,

    /// <summary>Nothing to do: already settled (by a request first) or not due.</summary>
    NothingToDo,

    /// <summary>The provider could not be reached, so the order is left as it is and found again.</summary>
    ProviderUnreachable,
}

/// <summary>
/// The one code path that settles orders without a client waiting: request paths and feature 005's jobs both call it
/// (research R71, FR-404). Every method forwards its <see cref="CancellationToken"/>.
/// </summary>
public interface IOrderSettlement
{
    /// <summary>
    /// Settles every unknown or stale pending payment attempt of the order with the provider (data-model.md "Resolution",
    /// research R59, R60): charges, refunds and automatic reversals. <paramref name="attendeeId"/> limits it to that
    /// attendee's order; organizer operations and jobs pass <see langword="null"/>. An unreachable provider leaves the
    /// attempt as it is.
    /// </summary>
    Task<SettlementResult> ResolvePendingPaymentAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the expiry of an order whose hold (and payment grace) ended before <paramref name="now"/>: locks the order,
    /// re-checks under the lock and saves once. An order settled meanwhile is left alone (FR-405).
    /// </summary>
    Task<SettlementResult> ExpireAsync(Guid orderId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Sends one automatic reversal to the provider outside any transaction, then records its outcome.</summary>
    Task SendReversalAsync(Guid orderId, Guid reversalId, CancellationToken cancellationToken);
}
