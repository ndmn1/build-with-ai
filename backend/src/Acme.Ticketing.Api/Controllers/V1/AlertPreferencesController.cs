using Acme.Ticketing.Api.Contracts.Notifications;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Application.Notifications;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// The alert preferences of the caller's organizer's users (contracts/notifications-api.md): what each user wants to be alerted about and
/// where. Addresses are always masked in a response. Read with <c>notifications:read</c>, changed with <c>notifications:manage</c>.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/alert-preferences")]
public sealed class AlertPreferencesController(IAlertPreferenceService preferences) : ControllerBase
{
    /// <summary>Lists the alert preferences, paged and sorted by <c>userId</c>. Paging is returned in <c>meta</c>.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.NotificationsRead)]
    [AllowedQueryParameters("page", "pageSize")]
    [ProducesResponseType<Envelope<IReadOnlyList<AlertPreferenceResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ListAlertPreferencesRequest request, CancellationToken cancellationToken) =>
        Ok(await preferences.ListAsync(request.ToQuery(), cancellationToken));

    /// <summary>Gets one user's alert preference. The email and phone are masked; the stored value is never returned.</summary>
    [HttpGet("{userId}")]
    [Authorize(Policy = Permissions.NotificationsRead)]
    [ProducesResponseType<Envelope<AlertPreferenceResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(string userId, CancellationToken cancellationToken) =>
        Ok(await preferences.GetAsync(userId, cancellationToken));

    /// <summary>
    /// Creates (201 with <c>Location</c>) or fully replaces (200) a user's preference: an omitted email or phone is cleared, so a masked
    /// value from a GET is never echoed back. Send the <c>version</c> you last read (0 or absent to create); a stale version gets 409.
    /// </summary>
    [HttpPut("{userId}")]
    [Authorize(Policy = Permissions.NotificationsManage)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<AlertPreferenceResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Envelope<AlertPreferenceResponse>>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Put(string userId, PutAlertPreferenceRequest request, CancellationToken cancellationToken)
    {
        var result = await preferences.PutAsync(request.ToCommand(userId), cancellationToken);
        return result.Created
            ? CreatedAtAction(nameof(Get), new { userId = result.Preference.UserId, version = RequestedVersion() }, result.Preference)
            : Ok(result.Preference);
    }

    /// <summary>Deletes a user's alert preference and its subscriptions for good; 404 when none exists.</summary>
    [HttpDelete("{userId}")]
    [Authorize(Policy = Permissions.NotificationsManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(string userId, CancellationToken cancellationToken)
    {
        await preferences.DeleteAsync(userId, cancellationToken);
        return NoContent();
    }

    private string RequestedVersion() => RouteData.Values["version"]?.ToString() ?? "1";
}
