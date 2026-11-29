using Acme.Ticketing.Api.Contracts.Events;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Application.Events;
using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// Events, the reference CRUD resource (API-01, contracts/events-api.md). Actions return plain models;
/// the envelope and the error format are applied centrally.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/events")]
public sealed class EventsController(IEventService events) : ControllerBase
{
    /// <summary>Creates an event.</summary>
    [HttpPost]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<EventResponse>>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateEventRequest request, CancellationToken cancellationToken)
    {
        var created = await events.CreateAsync(request.ToCommand(), cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id, version = RequestedVersion() }, created);
    }

    /// <summary>Gets one event by its ID.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<Envelope<EventResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        Ok(await events.GetAsync(id, cancellationToken));

    private string RequestedVersion() => RouteData.Values["version"]?.ToString() ?? "1";
}
