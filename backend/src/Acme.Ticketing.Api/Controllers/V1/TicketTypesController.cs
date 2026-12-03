using Acme.Ticketing.Api.Contracts.TicketTypes;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.TicketTypes;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// The ticket types of one of the caller's organizer's events (contracts/ticket-types-api.md), nested under the event
/// that owns them (API-14, FR-213). An unknown, deleted or other organizer's event gives 404 for every operation.
/// Each action names its permission (FR-220).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/events/{eventId:guid}/ticket-types")]
public sealed class TicketTypesController(ITicketTypeService ticketTypes) : ControllerBase
{
    /// <summary>
    /// Adds a ticket type to an event that has not ended. The event's ticket types share one currency, at most 50 of
    /// them may exist, and together they may not offer more tickets than the event's venue holds.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Permissions.TicketTypesWrite)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<TicketTypeResponse>>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(Guid eventId, CreateTicketTypeRequest request, CancellationToken cancellationToken)
    {
        var created = await ticketTypes.CreateAsync(request.ToCommand(eventId), cancellationToken);
        return CreatedAtAction(nameof(Get), new { eventId, id = created.Id, version = RequestedVersion() }, created);
    }

    /// <summary>
    /// Lists the event's ticket types, cheapest first by default. <c>meta.ticketsOffered</c> is the tickets all of them
    /// offer together, whatever the page.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Permissions.TicketTypesRead)]
    [AllowedQueryParameters("page", "pageSize", "sort")]
    [ProducesResponseType<TicketTypeListEnvelope>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(Guid eventId, [FromQuery] ListTicketTypesRequest request, CancellationToken cancellationToken) =>
        Ok(await ticketTypes.ListAsync(request.ToQuery(eventId), cancellationToken));

    /// <summary>Gets one ticket type of the event by its ID.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.TicketTypesRead)]
    [ProducesResponseType<Envelope<TicketTypeResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid eventId, Guid id, CancellationToken cancellationToken) =>
        Ok(await ticketTypes.GetAsync(eventId, id, cancellationToken));

    /// <summary>
    /// Replaces a ticket type of an event that has not ended. Send the <c>version</c> you last read; a stale version gets
    /// 409. The event's version does not change.
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Permissions.TicketTypesWrite)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<TicketTypeResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid eventId, Guid id, UpdateTicketTypeRequest request, CancellationToken cancellationToken) =>
        Ok(await ticketTypes.UpdateAsync(request.ToCommand(eventId, id), cancellationToken));

    /// <summary>Deletes a ticket type of an event that has not ended, for good. No body and no version.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Permissions.TicketTypesWrite)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid eventId, Guid id, CancellationToken cancellationToken)
    {
        await ticketTypes.DeleteAsync(eventId, id, cancellationToken);
        return NoContent();
    }

    private string RequestedVersion() => RouteData.Values["version"]?.ToString() ?? "1";
}
