using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Application.CheckIns;
using Acme.Ticketing.Application.Identity;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>An event's attendance summary (contracts/attendance-and-lookup-api.md). Needs <c>check-ins:read</c>.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/events/{eventId:guid}/attendance")]
public sealed class AttendanceController(ICheckInQueryService queries) : ControllerBase
{
    /// <summary>
    /// Gets how many tickets were issued, how many were checked in and how many were not yet, in total and per ticket type.
    /// The three numbers come from one statement, so they always agree. Takes no query parameters.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Permissions.CheckInsRead)]
    [AllowedQueryParameters]
    [ProducesResponseType<Envelope<AttendanceResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid eventId, CancellationToken cancellationToken) =>
        Ok(await queries.GetAttendanceAsync(eventId, cancellationToken));
}
