using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Identity;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Idempotency;

/// <summary>
/// <c>Idempotency-Key</c> handling for endpoints marked <see cref="IdempotentAttribute"/> (API-10, research R57,
/// contracts/idempotency.md). Runs after authorization, so 401, 403 and 429 never use a key. It checks the header,
/// fingerprints the request (method, path, canonical JSON body without <c>paymentToken</c>), claims the key for the caller in
/// the organizer, and then replays a finished request, answers 422 for a key reused with another request or 409 while the
/// first one runs. A claimed request's response is buffered; an exception is handed to the central exception handler
/// first, so the stored body is exactly the ProblemDetails a client gets. 2xx and 4xx responses except 409 are stored;
/// 409, 5xx and a client that disconnected release the key, so a retry is processed again.
/// </summary>
public sealed partial class IdempotencyMiddleware(RequestDelegate next, ILogger<IdempotencyMiddleware> logger)
{
    public const string HeaderName = "Idempotency-Key";

    public const string ReplayedHeaderName = "Idempotency-Replayed";

    public const int MaxKeyLength = 100;

    public const string InvalidKeyMessage = "An Idempotency-Key header of 1 to 100 printable characters is required.";

    /// <summary>The <see cref="HttpContext.Items"/> key under which the validated key is passed to the action.</summary>
    public const string KeyItem = "IdempotencyKey";

    private const string PaymentTokenField = "paymentToken";

    public async Task InvokeAsync(HttpContext context, IIdempotencyStore store, CurrentUser currentUser, IProblemDetailsService problems)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(problems);

        if (context.GetEndpoint()?.Metadata.GetMetadata<IdempotentAttribute>() is null)
        {
            await next(context);
            return;
        }

        var values = context.Request.Headers[HeaderName];
        if (values.Count != 1 || !IsValidKey(values[0]))
        {
            await WriteProblemAsync(context, problems, new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                [HeaderName] = [InvalidKeyMessage],
            })
            {
                Status = StatusCodes.Status400BadRequest,
                Detail = "See the errors property for details.",
            });
            return;
        }

        var key = values[0]!;
        context.Items[KeyItem] = key;
        var fingerprint = await FingerprintAsync(context.Request);
        var callerId = currentUser.UserId;

        switch (await store.TryClaimAsync(callerId, key, fingerprint, context.RequestAborted))
        {
            case IdempotencyClaim.Completed completed:
                await ReplayAsync(context, completed.Response);
                return;
            case IdempotencyClaim.Mismatch:
                await WriteProblemAsync(context, problems, new ProblemDetails
                {
                    Status = StatusCodes.Status422UnprocessableEntity,
                    Type = ProblemTypes.IdempotencyKeyReused,
                    Title = "Idempotency key reused",
                    Detail = "This Idempotency-Key was already used for a different request.",
                });
                return;
            case IdempotencyClaim.InProgress:
                await WriteProblemAsync(context, problems, new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict,
                    Type = ProblemTypes.IdempotencyKeyInUse,
                    Title = "Idempotency key in use",
                    Detail = "A request with this Idempotency-Key is still being processed.",
                });
                return;
            default:
                break;
        }

        await RunClaimedAsync(context, store, callerId, key);
    }

    /// <summary>1–100 printable ASCII characters (space to tilde), not only spaces.</summary>
    public static bool IsValidKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= MaxKeyLength && key.All(c => c is >= ' ' and <= '~');

    /// <summary>
    /// SHA-256 over the method, the path and the body re-serialized without whitespace (property order kept), with a
    /// top-level <c>paymentToken</c> removed: a retried payment may carry a newly issued one-time token (research R66). An empty
    /// body counts as <c>{}</c>; a body that is not JSON is hashed as sent.
    /// </summary>
    public static async Task<byte[]> FingerprintAsync(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.EnableBuffering();
        using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var body = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
        request.Body.Position = 0;

        return SHA256.HashData(Encoding.UTF8.GetBytes($"{request.Method}\n{request.PathBase}{request.Path}\n{Canonical(body)}"));
    }

    private static string Canonical(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "{}";
        }

        try
        {
            var node = JsonNode.Parse(body);
            if (node is JsonObject json)
            {
                json.Remove(PaymentTokenField);
            }

            return node?.ToJsonString() ?? "null";
        }
        catch (JsonException)
        {
            return body;
        }
    }

    private async Task RunClaimedAsync(HttpContext context, IIdempotencyStore store, string callerId, string key)
    {
        var response = context.Response;
        var original = response.Body;
        await using var buffer = new MemoryStream();
        response.Body = buffer;
        var settled = false;
        try
        {
            try
            {
                await next(context);
            }
            catch (Exception exception) when (!response.HasStarted)
            {
                // The central handler turns it into the ProblemDetails the client gets, so that is what is stored.
                buffer.SetLength(0);
                response.StatusCode = StatusCodes.Status500InternalServerError;
                response.Headers.Remove("Location");
                response.ContentType = null;

                // As the exception handler middleware does: no endpoint, so the same ProblemDetails writer answers.
                context.SetEndpoint(null);
                context.Request.RouteValues.Clear();
                var handled = false;
                foreach (var handler in context.RequestServices.GetServices<IExceptionHandler>())
                {
                    if (await handler.TryHandleAsync(context, exception, context.RequestAborted))
                    {
                        handled = true;
                        break;
                    }
                }

                if (!handled)
                {
                    throw;
                }
            }

            var status = response.StatusCode;
            var keep = !context.RequestAborted.IsCancellationRequested
                && status is >= 200 and < 500
                && status != StatusCodes.Status409Conflict;
            if (keep)
            {
                var body = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                var location = response.Headers.Location.Count > 0 ? response.Headers.Location.ToString() : null;
                await store.CompleteAsync(callerId, key, new StoredResponse(status, body, location), CancellationToken.None);
            }
            else
            {
                await store.ReleaseAsync(callerId, key, CancellationToken.None);
            }

            settled = true;
            response.Body = original;
            buffer.Position = 0;
            await buffer.CopyToAsync(original, context.RequestAborted);
        }
        finally
        {
            response.Body = original;
            if (!settled)
            {
                await ReleaseQuietlyAsync(store, callerId, key);
            }
        }
    }

    private async Task ReleaseQuietlyAsync(IIdempotencyStore store, string callerId, string key)
    {
        try
        {
            await store.ReleaseAsync(callerId, key, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The lease lapses on its own; the retry is then processed again.
            LogReleaseFailed(logger, ex.GetType().Name);
        }
    }

    private static async Task ReplayAsync(HttpContext context, StoredResponse stored)
    {
        var response = context.Response;
        response.StatusCode = stored.Status;
        response.Headers[ReplayedHeaderName] = "true";
        if (stored.Location is { } location)
        {
            response.Headers.Location = location;
        }

        if (stored.Body.Length > 0)
        {
            response.ContentType = stored.Status >= 400 ? "application/problem+json" : "application/json; charset=utf-8";
            await response.WriteAsync(stored.Body, Encoding.UTF8, context.RequestAborted);
        }
    }

    private static async Task WriteProblemAsync(HttpContext context, IProblemDetailsService problems, ProblemDetails problem)
    {
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status400BadRequest;

        // No endpoint, so the default ProblemDetails writer keeps the errors of a ValidationProblemDetails.
        context.SetEndpoint(null);
        await problems.WriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Releasing an Idempotency-Key claim failed ({Failure}); its lease will lapse")]
    private static partial void LogReleaseFailed(ILogger logger, string failure);
}
