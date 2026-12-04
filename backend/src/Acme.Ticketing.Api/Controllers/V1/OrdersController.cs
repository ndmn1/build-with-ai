using Acme.Ticketing.Api.Contracts.Orders;
using Acme.Ticketing.Api.Idempotency;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Orders;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// The caller's organizer's orders, whoever placed them (contracts/orders-api.md; research R53). Reading needs
/// <c>orders:read</c> and refunding <c>orders:refund</c>; another organizer's order is 404.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/orders")]
public sealed class OrdersController(IOrderAdminService orders) : ControllerBase
{
    /// <summary>
    /// Lists orders: paged, filtered by event, ticket type, effective status, buyer email and placed time, and sorted by
    /// placed time (default, newest first) or total. Paging is returned in <c>meta</c>.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Permissions.OrdersRead)]
    [AllowedQueryParameters("page", "pageSize", "eventId", "ticketTypeId", "status", "buyerEmail", "placedFrom", "placedTo", "sortBy", "sortDirection")]
    [ProducesResponseType<Envelope<IReadOnlyList<AdminOrderSummaryResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ListOrdersRequest request, CancellationToken cancellationToken) =>
        Ok(await orders.ListAsync(request.ToQuery(), cancellationToken));

    /// <summary>
    /// Gets one order with its lines, every payment and refund attempt (oldest first) and its tickets. A payment whose
    /// outcome is unknown is settled with the provider first.
    /// </summary>
    [HttpGet("{orderId:guid}")]
    [Authorize(Policy = Permissions.OrdersRead)]
    [ProducesResponseType<Envelope<AdminOrderResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid orderId, CancellationToken cancellationToken) =>
        Ok(await orders.GetAsync(orderId, cancellationToken));

    /// <summary>
    /// Refunds a paid order in full: its tickets become void and available again. No body (or <c>{}</c>). After a 502 or
    /// 503, retry with the same <c>Idempotency-Key</c>: the order is never refunded twice.
    /// </summary>
    [HttpPost("{orderId:guid}/refund")]
    [Authorize(Policy = Permissions.OrdersRefund)]
    [Idempotent]
    [ProducesResponseType<Envelope<AdminOrderResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Refund(Guid orderId, CancellationToken cancellationToken) =>
        Ok(await orders.RefundAsync(orderId, RequestKey(), cancellationToken));

    private string RequestKey() =>
        HttpContext.Items[IdempotencyMiddleware.KeyItem] as string
        ?? throw new InvalidOperationException("The idempotency middleware did not run for this action.");
}
