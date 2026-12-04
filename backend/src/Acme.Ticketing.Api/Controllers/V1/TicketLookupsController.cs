using Acme.Ticketing.Api.Contracts.CheckIns;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.OpenApi;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Identity;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// Ticket lookups (contracts/attendance-and-lookup-api.md; feature 006 research R87). Allowed for <c>check-ins:write</c> or
/// <c>check-ins:read</c>. A lookup changes nothing and needs no <c>Idempotency-Key</c>. It is a POST so that the ticket code,
/// a secret, is in the body and never in a URL.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/events/{eventId:guid}/ticket-lookups")]
public sealed class TicketLookupsController(ICheckInQueryService queries) : ControllerBase
{
    /// <summary>
    /// Looks a ticket up by its code: <c>valid</c>, <c>void</c> or <c>checkedIn</c> (with the first check-in). It names the
    /// ticket's own event, which may differ from this one. Never returns the buyer, the order or the full code.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Permissions.CheckInsLookup)]
    [DocumentedResponse(StatusCodes.Status404NotFound, "The event is not found, or the ticket code is not recognized (problem type `ticket-code-not-recognized`).")]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<TicketLookupResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> Lookup(Guid eventId, TicketLookupRequest request, CancellationToken cancellationToken) =>
        Ok(await queries.LookupAsync(eventId, request.TicketCode, cancellationToken));
}
