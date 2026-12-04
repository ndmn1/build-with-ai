using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Acme.Ticketing.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Acme.Ticketing.Infrastructure.Payments;

/// <summary>
/// The typed client for the provider-neutral sandbox contract (contracts/payment-provider.md; B03, INT-03, research R58).
/// The resilience handler around it gives the total timeout, GET-only retries and the circuit breaker. Mutating calls send
/// the attempt's provider key as <c>Idempotency-Key</c>; the correlation ID is added by the shared delegating handler.
/// Provider answers become application outcomes here: no HTTP exception leaves this class, the token is never logged, and
/// decline messages are cut to 200 characters.
/// </summary>
public sealed partial class HttpPaymentGateway(HttpClient client, IOptions<PaymentsOptions> options, ILogger<HttpPaymentGateway> logger)
    : IPaymentGateway
{
    public const string DefaultChargeDecline = "The payment was declined.";

    public const string DefaultRefundDecline = "The refund was declined.";

    private const int ReasonMaxLength = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<GatewayResult> ChargeAsync(ChargeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = new { amount = request.AmountMinorUnits, currency = request.Currency, token = request.Token, reference = request.OrderId };
        return SendAsync(HttpMethod.Post, "v1/charges", body, request.ProviderKey, DefaultChargeDecline, lookup: false, cancellationToken);
    }

    public Task<GatewayResult> GetChargeAsync(string providerKey, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, $"v1/charges/by-key/{Uri.EscapeDataString(providerKey)}", null, null, DefaultChargeDecline, lookup: true, cancellationToken);

    public Task<GatewayResult> RefundAsync(RefundRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = new { chargeId = request.ChargeReference, amount = request.AmountMinorUnits, currency = request.Currency, reference = request.OrderId };
        return SendAsync(HttpMethod.Post, "v1/refunds", body, request.ProviderKey, DefaultRefundDecline, lookup: false, cancellationToken);
    }

    public Task<GatewayResult> GetRefundAsync(string providerKey, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, $"v1/refunds/by-key/{Uri.EscapeDataString(providerKey)}", null, null, DefaultRefundDecline, lookup: true, cancellationToken);

    /// <summary>A provider decline message as stored: trimmed, cut to 200 characters, or the default when empty.</summary>
    public static string ReasonOf(string? message, string fallback)
    {
        var trimmed = message?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return fallback;
        }

        return trimmed.Length > ReasonMaxLength ? trimmed[..ReasonMaxLength] : trimmed;
    }

    private async Task<GatewayResult> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey,
        string defaultDecline,
        bool lookup,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(method, path);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
        if (idempotencyKey is not null)
        {
            message.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (body is not null)
        {
            message.Content = JsonContent.Create(body, options: Json);
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or BrokenCircuitException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogUnavailable(logger, method.Method, ex.GetType().Name);
            throw new PaymentProviderUnavailableException("The payment provider could not be reached in time.", ex);
        }

        using (response)
        {
            var status = response.StatusCode;
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                LogCredentialRefused(logger, (int)status);
                throw new PaymentProviderUnavailableException("The payment provider refused the API key.");
            }

            if (lookup && status == HttpStatusCode.NotFound)
            {
                return GatewayResult.NotFound;
            }

            if (!lookup && status == HttpStatusCode.BadRequest)
            {
                var error = await ReadAsync<ProviderError>(response, cancellationToken);
                return GatewayResult.Rejected(error?.Error ?? "invalid_request");
            }

            if ((lookup && status == HttpStatusCode.OK) || (!lookup && status is HttpStatusCode.Created or HttpStatusCode.OK))
            {
                var answer = await ReadAsync<ProviderAnswer>(response, cancellationToken)
                    ?? throw new PaymentProviderUnavailableException("The payment provider sent an unreadable answer.");
                return answer.Status switch
                {
                    "succeeded" => GatewayResult.Succeeded(answer.Id),
                    "declined" => GatewayResult.Declined(ReasonOf(answer.DeclineMessage, defaultDecline), answer.Id),
                    _ => throw new PaymentProviderUnavailableException("The payment provider sent an unknown status."),
                };
            }

            LogUnexpectedStatus(logger, method.Method, (int)status);
            throw new PaymentProviderUnavailableException($"The payment provider answered {(int)status}.");
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The payment provider refused the API key ({StatusCode}); check Payments:ApiKey")]
    private static partial void LogCredentialRefused(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payment provider {Method} call failed: {Failure}")]
    private static partial void LogUnavailable(ILogger logger, string method, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payment provider {Method} call answered {StatusCode}")]
    private static partial void LogUnexpectedStatus(ILogger logger, string method, int statusCode);

    private sealed record ProviderAnswer(string? Id, string? Status, string? DeclineCode, string? DeclineMessage);

    private sealed record ProviderError(string? Error);
}
