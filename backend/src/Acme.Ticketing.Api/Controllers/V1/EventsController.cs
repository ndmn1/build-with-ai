using Acme.Ticketing.Api.Contracts.Events;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.Identity;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// Events, the reference CRUD resource (API-01, contracts/events-api.md). Actions return plain models;
/// the envelope and the error format are applied centrally. Each action names its permission (FR-111).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/events")]
public sealed class EventsController(IEventService events) : ControllerBase
{
    /// <summary>Creates an event.</summary>
    [HttpPost]
    [Authorize(Policy = Permissions.EventsWrite)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<EventResponse>>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateEventRequest request, CancellationToken cancellationToken)
    {
        var created = await events.CreateAsync(request.ToCommand(), cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id, version = RequestedVersion() }, created);
    }

    /// <summary>Lists events: paged, filtered and sorted. Paging is returned in <c>meta</c>.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.EventsRead)]
    [AllowedQueryParameters("page", "pageSize", "title", "startsFrom", "startsTo", "venueId", "sort")]
    [ProducesResponseType<Envelope<IReadOnlyList<EventResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ListEventsRequest request, CancellationToken cancellationToken) =>
        Ok(await events.ListAsync(request.ToQuery(), cancellationToken));

    /// <summary>Gets one event by its ID.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.EventsRead)]
    [ProducesResponseType<Envelope<EventResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        Ok(await events.GetAsync(id, cancellationToken));

    /// <summary>Replaces an event. Send the <c>version</c> you last read; a stale version gets 409.</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Permissions.EventsWrite)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<EventResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, UpdateEventRequest request, CancellationToken cancellationToken) =>
        Ok(await events.UpdateAsync(request.ToCommand(id), cancellationToken));

    /// <summary>Deletes an event. No body and no version; deleting again returns 404.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Permissions.EventsWrite)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await events.DeleteAsync(id, cancellationToken);
        return NoContent();
    }

    private string RequestedVersion() => RouteData.Values["version"]?.ToString() ?? "1";
}
