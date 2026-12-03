using Acme.Ticketing.Api.Contracts.Venues;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Venues;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// The caller's organizer's venues (contracts/venues-api.md), following the events pattern (API-01). Actions return
/// plain models; the envelope and the error format are applied centrally. Each action names its permission (FR-220).
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/venues")]
public sealed class VenuesController(IVenueService venues) : ControllerBase
{
    /// <summary>Creates a venue. Its name must be unique in the organizer, ignoring case.</summary>
    [HttpPost]
    [Authorize(Policy = Permissions.VenuesWrite)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<VenueResponse>>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateVenueRequest request, CancellationToken cancellationToken)
    {
        var created = await venues.CreateAsync(request.ToCommand(), cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id, version = RequestedVersion() }, created);
    }

    /// <summary>Lists venues: paged, filtered and sorted. Paging is returned in <c>meta</c>.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.VenuesRead)]
    [AllowedQueryParameters("page", "pageSize", "name", "city", "country", "sort")]
    [ProducesResponseType<Envelope<IReadOnlyList<VenueResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ListVenuesRequest request, CancellationToken cancellationToken) =>
        Ok(await venues.ListAsync(request.ToQuery(), cancellationToken));

    /// <summary>Gets one venue by its ID.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.VenuesRead)]
    [ProducesResponseType<Envelope<VenueResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        Ok(await venues.GetAsync(id, cancellationToken));

    /// <summary>
    /// Replaces a venue. Send the <c>version</c> you last read; a stale version gets 409. The capacity can't drop below
    /// the tickets a current event at the venue offers.
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Permissions.VenuesWrite)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<VenueResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, UpdateVenueRequest request, CancellationToken cancellationToken) =>
        Ok(await venues.UpdateAsync(request.ToCommand(id), cancellationToken));

    /// <summary>Deletes a venue for good. No body and no version; a venue a current event uses gets 409.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Permissions.VenuesWrite)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await venues.DeleteAsync(id, cancellationToken);
        return NoContent();
    }

    private string RequestedVersion() => RouteData.Values["version"]?.ToString() ?? "1";
}
