using Acme.Ticketing.Api.Contracts.Orders;
using Acme.Ticketing.Api.Idempotency;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Api.Security;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Orders;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// The signed-in attendee's own orders (contracts/my-orders-api.md; research R53). Every action needs
/// <c>orders:buy</c>; another attendee's or organizer's order is 404. Placing and paying need an <c>Idempotency-Key</c> and
/// count against the <c>purchase</c> rate limit.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/me/orders")]
public sealed class MyOrdersController(IOrderService orders) : ControllerBase
{
    /// <summary>
    /// Places an order for tickets of one event; the tickets are held for 15 minutes while the order awaits payment. An
    /// order with a total of 0 is paid at once and gets its tickets. Repeating the request with the same
    /// <c>Idempotency-Key</c> returns the same answer.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Permissions.OrdersBuy)]
    [Idempotent]
    [EnableRateLimiting(RateLimitingSetup.PurchasePolicy)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<OrderResponse>>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> Place(PlaceOrderRequest request, CancellationToken cancellationToken)
    {
        var placed = await orders.PlaceAsync(request.ToCommand(RequestKey()), cancellationToken);
        return CreatedAtAction(nameof(Get), new { orderId = placed.Id, version = RequestedVersion() }, placed);
    }

    /// <summary>Lists the attendee's orders, newest first. Paging is returned in <c>meta</c>.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.OrdersBuy)]
    [AllowedQueryParameters("page", "pageSize")]
    [ProducesResponseType<Envelope<IReadOnlyList<OrderSummaryResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ListMyOrdersRequest request, CancellationToken cancellationToken) =>
        Ok(await orders.ListMyAsync(request.Page, request.PageSize, cancellationToken));

    /// <summary>
    /// Gets one of the attendee's orders with its lines, latest payment and tickets. A payment whose outcome is unknown is
    /// settled with the provider first.
    /// </summary>
    [HttpGet("{orderId:guid}")]
    [Authorize(Policy = Permissions.OrdersBuy)]
    [ProducesResponseType<Envelope<OrderResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid orderId, CancellationToken cancellationToken) =>
        Ok(await orders.GetMyAsync(orderId, cancellationToken));

    /// <summary>
    /// Pays an order awaiting payment with a one-time payment token from the provider. On success the order is paid and
    /// its tickets are issued. After a 503, retry with the same <c>Idempotency-Key</c>: the order is never charged twice.
    /// </summary>
    [HttpPost("{orderId:guid}/pay")]
    [Authorize(Policy = Permissions.OrdersBuy)]
    [Idempotent]
    [EnableRateLimiting(RateLimitingSetup.PurchasePolicy)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<OrderResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status402PaymentRequired, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Pay(Guid orderId, PayOrderRequest request, CancellationToken cancellationToken) =>
        Ok(await orders.PayAsync(request.ToCommand(orderId, RequestKey()), cancellationToken));

    /// <summary>Cancels an order awaiting payment; its tickets are available again at once.</summary>
    [HttpPost("{orderId:guid}/cancel")]
    [Authorize(Policy = Permissions.OrdersBuy)]
    [ProducesResponseType<Envelope<OrderResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Cancel(Guid orderId, CancellationToken cancellationToken) =>
        Ok(await orders.CancelAsync(orderId, cancellationToken));

    private string RequestKey() =>
        HttpContext.Items[IdempotencyMiddleware.KeyItem] as string
        ?? throw new InvalidOperationException("The idempotency middleware did not run for this action.");

    private string RequestedVersion() => RouteData.Values["version"]?.ToString() ?? "1";
}
