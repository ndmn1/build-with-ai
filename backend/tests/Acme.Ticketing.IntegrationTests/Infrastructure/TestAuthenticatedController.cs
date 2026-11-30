using Acme.Ticketing.Application.Abstractions;
using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// A test-only endpoint protected by the fallback policy (a signed-in user, no permission), so tests can
/// observe the request identity, also after a delay. Left out of the authorization matrix (research R36).
/// </summary>
[ApiController]
[ApiVersionNeutral]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/test-auth")]
public sealed class TestAuthenticatedController(ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("whoami")]
    public async Task<IActionResult> WhoAmI([FromQuery] int delayMs, CancellationToken cancellationToken)
    {
        if (delayMs > 0)
        {
            await Task.Delay(delayMs, cancellationToken);
        }

        return Ok(new WhoAmIResponse(currentUser.UserId, currentUser.DisplayName));
    }

    public sealed record WhoAmIResponse(string UserId, string? DisplayName);
}
