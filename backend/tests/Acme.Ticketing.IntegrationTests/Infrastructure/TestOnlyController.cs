using System.Text.Json;
using Acme.Ticketing.Infrastructure.Persistence;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// Endpoints that exist only in the test host, to drive error paths the real API can't trigger on demand
/// (500, timeout, body limits, database outage, outbound calls, sensitive log values). Anonymous, so the
/// feature 001 tests that call it keep working; the authorization matrix leaves it out (research R36).
/// </summary>
[AllowAnonymous]
[ApiController]
[ApiVersionNeutral]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/test")]
public sealed partial class TestOnlyController(
    TicketingDbContext db,
    IHttpClientFactory httpClientFactory,
    ILogger<TestOnlyController> logger) : ControllerBase
{
    public const string OutboundClientName = "test-outbound";

    public const string SecretInException = "SELECT secret FROM vault WHERE password = 'hunter2'";

    [HttpGet("throw")]
    public IActionResult Throw() => throw new InvalidOperationException(SecretInException);

    [HttpGet("slow")]
    public async Task<IActionResult> Slow(CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        return Ok(new EchoResponse(0));
    }

    [HttpPost("echo")]
    [Consumes("application/json")]
    public IActionResult Echo([FromBody] JsonElement body) => Ok(new EchoResponse(body.GetRawText().Length));

    [HttpPost("echo-large")]
    [Consumes("application/json")]
    [RequestSizeLimit(2_097_152)]
    public IActionResult EchoLarge([FromBody] JsonElement body) => Ok(new EchoResponse(body.GetRawText().Length));

    [HttpGet("db")]
    public async Task<IActionResult> Database(CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);
        return Ok(new EchoResponse(1));
    }

    [HttpGet("outbound")]
    public async Task<IActionResult> Outbound(CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(OutboundClientName);
        using var response = await client.GetAsync(new Uri("http://stub.test/ping"), cancellationToken);
        return StatusCode(StatusCodes.Status200OK, new EchoResponse((int)response.StatusCode));
    }

    [HttpGet("log-sensitive")]
    public IActionResult LogSensitive()
    {
        LogSignIn(logger, "ann@example.com", "hunter2", new SignInAttempt("ann", "hunter2", "tok-123", new Contact("ann@example.com", "+84 555 0100")));
        return Ok(new EchoResponse(0));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-in by {Email} with {Password} as {@Attempt}")]
    private static partial void LogSignIn(ILogger logger, string email, string password, SignInAttempt attempt);

    public sealed record EchoResponse(int Length);

    public sealed record SignInAttempt(string UserName, string Password, string AccessToken, Contact Contact);

    public sealed record Contact(string Email, string Phone);
}
