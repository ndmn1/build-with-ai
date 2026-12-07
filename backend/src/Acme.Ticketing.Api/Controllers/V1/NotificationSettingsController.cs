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
/// The caller's organizer's notification settings (contracts/notifications-api.md): one resource per organizer, read with
/// <c>notifications:read</c> and replaced with <c>notifications:manage</c> (organizer admins). The organizer comes only from the token.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/notification-settings")]
public sealed class NotificationSettingsController(INotificationSettingsService settings) : ControllerBase
{
    /// <summary>Gets the organizer's notification settings, or the defaults (<c>version</c> 0, notifications off) when none are stored.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.NotificationsRead)]
    [ProducesResponseType<Envelope<NotificationSettingsResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken) =>
        Ok(await settings.GetAsync(cancellationToken));

    /// <summary>
    /// Replaces the settings. Send the <c>version</c> you last read (0 or absent when none is stored yet); a stale version gets 409.
    /// Contact values are masked in the audit record <c>notification-settings.updated</c>.
    /// </summary>
    [HttpPut]
    [Authorize(Policy = Permissions.NotificationsManage)]
    [Consumes("application/json")]
    [ProducesResponseType<Envelope<NotificationSettingsResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Put(UpdateNotificationSettingsRequest request, CancellationToken cancellationToken) =>
        Ok(await settings.UpdateAsync(request.ToCommand(), cancellationToken));
}
