using System.Net;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Reference;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Payments;

/// <summary>
/// INT-03 How to verify (T065, T123): the real typed client with its resilience handler against a fake HTTP server on a
/// real socket: mappings, headers, minor units, GET-only retries, the timeout and the circuit breaker with its readiness check.
/// </summary>
public sealed class HttpPaymentGatewayTests : IAsyncLifetime
{
    private FakePaymentProviderServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await FakePaymentProviderServer.StartAsync();

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task A_successful_charge_sends_the_key_amount_in_minor_units_and_bearer_credential()
    {
        await using var factory = CreateFactory();
        var gateway = factory.Services.GetRequiredService<IPaymentGateway>();
        var orderId = Guid.CreateVersion7();

        var result = await gateway.ChargeAsync(new ChargeRequest("key-1", CurrencyCodes.ToMinorUnits(75.00m, "EUR"), "EUR", "tok_sandbox_success", orderId), default);

        result.Outcome.ShouldBe(GatewayOutcome.Succeeded);
        result.Reference.ShouldBe("ch_sbx_default");
        var request = _server.Requests.Single();
        request.Method.ShouldBe("POST");
        request.Path.ShouldBe("/v1/charges");
        request.Headers["Idempotency-Key"].ShouldBe("key-1");
        request.Headers["Authorization"].ShouldBe("Bearer test-api-key");
        request.Body!["amount"]!.GetValue<long>().ShouldBe(7500);
        request.Body["currency"]!.GetValue<string>().ShouldBe("EUR");
        request.Body["token"]!.GetValue<string>().ShouldBe("tok_sandbox_success");
        request.Body["reference"]!.GetValue<Guid>().ShouldBe(orderId);
    }

    [Fact]
    public void Minor_units_follow_the_currency()
    {
        CurrencyCodes.ToMinorUnits(75.00m, "EUR").ShouldBe(7500);
        CurrencyCodes.ToMinorUnits(1500m, "JPY").ShouldBe(1500);
        CurrencyCodes.ToMinorUnits(1.234m, "KWD").ShouldBe(1234);
        Should.Throw<ArgumentException>(() => CurrencyCodes.ToMinorUnits(1.5m, "JPY"));
    }

    [Fact]
    public async Task A_decline_maps_with_its_reason_cut_to_200_characters_and_an_empty_one_gets_the_default()
    {
        await using var factory = CreateFactory();
        var gateway = factory.Services.GetRequiredService<IPaymentGateway>();
        _server.Script(
            (201, new { id = "ch_1", status = "declined", declineCode = "x", declineMessage = new string('m', 500) }),
            (201, new { id = "ch_2", status = "declined", declineMessage = "" }),
            (201, new { id = "re_1", status = "declined", declineMessage = "" }));

        var long1 = await gateway.ChargeAsync(Charge("k1"), default);
        var empty = await gateway.ChargeAsync(Charge("k2"), default);
        var refund = await gateway.RefundAsync(new RefundRequest("k3", "ch_1", 100, "EUR", Guid.CreateVersion7()), default);

        long1.Outcome.ShouldBe(GatewayOutcome.Declined);
        long1.Reason!.Length.ShouldBe(200);
        empty.Reason.ShouldBe("The payment was declined.");
        refund.Reason.ShouldBe("The refund was declined.");
    }

    [Fact]
    public async Task An_invalid_token_is_rejected_and_nothing_is_retried()
    {
        await using var factory = CreateFactory();
        var gateway = factory.Services.GetRequiredService<IPaymentGateway>();
        _server.Script((400, new { error = "token_used" }));

        var result = await gateway.ChargeAsync(Charge("k1"), default);

        result.Outcome.ShouldBe(GatewayOutcome.Rejected);
        result.Reason.ShouldBe("token_used");
        _server.Requests.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(429)]
    [InlineData(408)]
    public async Task A_credential_refusal_or_a_server_error_is_unavailable_and_a_charge_is_never_retried(int status)
    {
        await using var factory = CreateFactory();
        var gateway = factory.Services.GetRequiredService<IPaymentGateway>();
        _server.Default = _ => (status, null);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => gateway.ChargeAsync(Charge("k1"), default));

        _server.Count("POST", "/v1/charges").ShouldBe(1);
    }

    [Fact]
    public async Task A_lookup_maps_found_declined_and_not_found_and_retries_server_errors()
    {
        await using var factory = CreateFactory();
        var gateway = factory.Services.GetRequiredService<IPaymentGateway>();
        _server.Script(
            (200, new { id = "ch_1", status = "succeeded" }),
            (200, new { id = "ch_2", status = "declined", declineMessage = "No funds." }),
            (404, null),
            (500, null),
            (500, null),
            (200, new { id = "ch_3", status = "succeeded" }));

        var found = await gateway.GetChargeAsync("a", default);
        var declined = await gateway.GetChargeAsync("b", default);
        var none = await gateway.GetChargeAsync("c", default);
        var retried = await gateway.GetChargeAsync("d", default);

        found.Outcome.ShouldBe(GatewayOutcome.Succeeded);
        declined.Outcome.ShouldBe(GatewayOutcome.Declined);
        declined.Reason.ShouldBe("No funds.");
        none.Outcome.ShouldBe(GatewayOutcome.NotFound);
        retried.Outcome.ShouldBe(GatewayOutcome.Succeeded);
        retried.Reference.ShouldBe("ch_3");
        _server.Requests.Where(r => r.Path.EndsWith("/d", StringComparison.Ordinal)).Count().ShouldBe(3);
        _server.Requests.First().Path.ShouldBe("/v1/charges/by-key/a");
    }

    [Fact]
    public async Task A_refund_and_its_lookup_use_the_refund_endpoints()
    {
        await using var factory = CreateFactory();
        var gateway = factory.Services.GetRequiredService<IPaymentGateway>();
        _server.Script((201, new { id = "re_1", status = "succeeded" }), (200, new { id = "re_1", status = "succeeded" }), (404, null));

        var refund = await gateway.RefundAsync(new RefundRequest("rk", "ch_1", 7500, "EUR", Guid.CreateVersion7()), default);
        var found = await gateway.GetRefundAsync("rk", default);
        var none = await gateway.GetRefundAsync("other", default);

        refund.Outcome.ShouldBe(GatewayOutcome.Succeeded);
        found.Outcome.ShouldBe(GatewayOutcome.Succeeded);
        none.Outcome.ShouldBe(GatewayOutcome.NotFound);
        var request = _server.Requests.First();
        request.Path.ShouldBe("/v1/refunds");
        request.Headers["Idempotency-Key"].ShouldBe("rk");
        request.Body!["chargeId"]!.GetValue<string>().ShouldBe("ch_1");
        request.Body["amount"]!.GetValue<long>().ShouldBe(7500);
    }

    [Fact]
    public async Task An_answer_after_the_total_timeout_is_unavailable()
    {
        await using var factory = CreateFactory(timeoutSeconds: 1);
        var gateway = factory.Services.GetRequiredService<IPaymentGateway>();
        _server.Delay = TimeSpan.FromSeconds(5);

        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => gateway.ChargeAsync(Charge("k1"), default));
    }

    [Fact]
    public async Task The_circuit_opens_after_failures_then_fails_fast_and_readiness_shows_degraded_but_ok()
    {
        await using var factory = CreateFactory(breaker: true);
        var gateway = factory.Services.GetRequiredService<IPaymentGateway>();
        _server.Default = _ => (500, null);
        using var client = factory.CreateClient();

        (await Ready(client)).Status.ShouldBe(MessagingTestMode.ExpectedReadiness);
        for (var i = 0; i < 6; i++)
        {
            await Should.ThrowAsync<PaymentProviderUnavailableException>(() => gateway.ChargeAsync(Charge($"k{i}"), default));
        }

        var callsWhenOpen = _server.Requests.Count;
        await Should.ThrowAsync<PaymentProviderUnavailableException>(() => gateway.ChargeAsync(Charge("after"), default));

        _server.Requests.Count.ShouldBe(callsWhenOpen);
        var ready = await Ready(client);
        ready.Code.ShouldBe(HttpStatusCode.OK);
        ready.Status.ShouldBe("Degraded");
        ready.Checks["payment-provider"].ShouldBe("Degraded");
        ready.Checks["database"].ShouldBe("Healthy");
    }

    [Fact]
    public async Task The_simulated_provider_reports_healthy()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var ready = await Ready(client);

        ready.Checks["payment-provider"].ShouldBe("Healthy");
    }

    private static ChargeRequest Charge(string key) => new(key, 100, "EUR", "tok_sandbox_success", Guid.CreateVersion7());

    private ApiFactory CreateFactory(int timeoutSeconds = 10, bool breaker = false)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "Http",
            ["Payments:BaseUrl"] = _server.BaseUrl,
            ["Payments:ApiKey"] = "test-api-key",
            ["Payments:TimeoutSeconds"] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Orders:StalePaymentSeconds"] = "60",
        };
        if (breaker)
        {
            settings["Payments:CircuitBreaker:MinimumThroughput"] = "5";
            settings["Payments:CircuitBreaker:FailureRatio"] = "0.5";
            settings["Payments:CircuitBreaker:BreakDurationSeconds"] = "60";
        }

        // Development allows the plain HTTP address of the fake server.
        return new ApiFactory(new ApiFactoryOptions { Environment = "Development", Settings = settings });
    }

    private static async Task<(HttpStatusCode Code, string Status, Dictionary<string, string> Checks)> Ready(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add(ApiFactory.TestRemoteIpHeader, "127.0.0.1");
        var response = await client.SendAsync(request);
        var body = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var checks = body["checks"]!.AsObject().ToDictionary(c => c.Key, c => c.Value!["status"]!.GetValue<string>());
        return (response.StatusCode, body["status"]!.GetValue<string>(), checks);
    }
}
