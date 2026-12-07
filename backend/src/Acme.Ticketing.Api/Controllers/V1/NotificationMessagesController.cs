using Acme.Ticketing.Api.Contracts.Notifications;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Api.OpenApi;
using Acme.Ticketing.Api.Security;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Notifications;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// The caller's organizer's notification messages (contracts/notifications-api.md): the delivery log, test messages and retries. A message
/// is one delivery to one recipient on one channel; the recipient is always masked. Read with <c>notifications:read</c>, changed with
/// <c>notifications:manage</c>. Another organizer's message is 404.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/notification-messages")]
public sealed class NotificationMessagesController(INotificationMessageService messages) : ControllerBase
{
    /// <summary>
    /// Lists messages, paged, filtered by status, channel, kind and creation time, and sorted by <c>createdAt</c> (default, newest
    /// first) or <c>status</c>. Paging is returned in <c>meta</c>.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Permissions.NotificationsRead)]
    [AllowedQueryParameters("page", "pageSize", "status", "channel", "kind", "createdFrom", "createdTo", "sort")]
    [ProducesResponseType<Envelope<IReadOnlyList<NotificationMessageResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ListNotificationMessagesRequest request, CancellationToken cancellationToken) =>
        Ok(await messages.ListAsync(request.ToQuery(), cancellationToken));

    /// <summary>Gets one message by its ID.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.NotificationsRead)]
    [ProducesResponseType<Envelope<NotificationMessageResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        Ok(await messages.GetAsync(id, cancellationToken));

    /// <summary>
    /// Queues a test message to an address you give; it is kept only for the test. The dispatcher sends it: read the result with the
    /// <c>Location</c>. Counts toward the daily cap and against the <c>notification-test</c> rate limit.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Permissions.NotificationsManage)]
    [EnableRateLimiting(RateLimitingSetup.NotificationTestPolicy)]
    [DocumentedResponse(StatusCodes.Status422UnprocessableEntity, "Notifications are off for the organizer (problem type `notifications-off`).")]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<NotificationMessageResponse>>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public async Task<IActionResult> QueueTest(QueueTestMessageRequest request, CancellationToken cancellationToken)
    {
        var queued = await messages.QueueTestAsync(request.ToCommand(), cancellationToken);
        return AcceptedAtAction(nameof(Get), new { id = queued.Id, version = RequestedVersion() }, queued);
    }

    /// <summary>
    /// Asks for a <c>failed</c> message to be tried again: it becomes <c>queued</c> with 0 attempts, due now. Any other status is 409
    /// (problem type <c>notification-not-retryable</c>), so a repeat finds <c>queued</c> and is refused.
    /// </summary>
    [HttpPost("{id:guid}/retries")]
    [Authorize(Policy = Permissions.NotificationsManage)]
    [DocumentedResponse(StatusCodes.Status409Conflict, "The message is not `failed` (problem type `notification-not-retryable`).")]
    [ProducesResponseType<Envelope<NotificationMessageResponse>>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Retry(Guid id, CancellationToken cancellationToken)
    {
        var retried = await messages.RetryAsync(id, cancellationToken);
        return AcceptedAtAction(nameof(Get), new { id = retried.Id, version = RequestedVersion() }, retried);
    }

    private string RequestedVersion() => RouteData.Values["version"]?.ToString() ?? "1";
}
