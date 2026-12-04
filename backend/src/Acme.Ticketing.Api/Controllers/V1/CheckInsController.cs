using Acme.Ticketing.Api.Contracts.CheckIns;
using Acme.Ticketing.Api.Idempotency;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Api.OpenApi;
using Acme.Ticketing.Api.Security;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Identity;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// An event's check-ins (contracts/check-ins-api.md; feature 006 research R87). Checking in needs <c>check-ins:write</c> (door
/// staff and organizer admins) and an <c>Idempotency-Key</c>, and counts against the <c>check-in</c> rate limit. Reading the
/// history needs <c>check-ins:read</c>. The organizer and the staff member come only from the token; another organizer's
/// event is 404.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/events/{eventId:guid}/check-ins")]
public sealed class CheckInsController(ICheckInService checkIns, ICheckInQueryService queries) : ControllerBase
{
    /// <summary>
    /// Checks a ticket in at the event's door. The first valid scan of a ticket admits it (201); every other scan is refused
    /// with a distinct problem type and records nothing: code not recognized (404), check-in not open, ticket for a
    /// different event, ticket already checked in and ticket void (422). Repeating the request with the same
    /// <c>Idempotency-Key</c> returns the same answer.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Permissions.CheckInsWrite)]
    [Idempotent]
    [EnableRateLimiting(RateLimitingSetup.CheckInPolicy)]
    [DocumentedResponse(StatusCodes.Status404NotFound, "The event is not found, or the ticket code is not recognized (problem type `ticket-code-not-recognized`).")]
    [DocumentedResponse(StatusCodes.Status422UnprocessableEntity, "The check-in is refused: `check-in-not-open`, `ticket-for-different-event`, `ticket-already-checked-in` or `ticket-void`; or this Idempotency-Key was already used for a different request (`idempotency-key-reused`).")]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<CheckInResponse>>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> CheckIn(Guid eventId, CheckInRequest request, CancellationToken cancellationToken)
    {
        var admitted = await checkIns.AdmitAsync(eventId, request.TicketCode, request.Gate, cancellationToken);

        // There is no single check-in to read, so the Location is the event's check-in list.
        return CreatedAtAction(nameof(List), new { eventId, version = RequestedVersion() }, admitted);
    }

    /// <summary>
    /// Lists the event's check-ins, newest first, paged by cursor: <c>meta.nextCursor</c> is the <c>cursor</c> of the next page
    /// and is absent on the last one. Filter by gate (ignoring case), staff member and a time range.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Permissions.CheckInsRead)]
    [AllowedQueryParameters("cursor", "pageSize", "gate", "staffId", "from", "to")]
    [ProducesResponseType<Envelope<IReadOnlyList<CheckInListItemResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(Guid eventId, [FromQuery] ListCheckInsRequest request, CancellationToken cancellationToken) =>
        Ok(await queries.ListAsync(request.ToCommand(eventId), cancellationToken));

    private string RequestedVersion() => RouteData.Values["version"]?.ToString() ?? "1";
}
