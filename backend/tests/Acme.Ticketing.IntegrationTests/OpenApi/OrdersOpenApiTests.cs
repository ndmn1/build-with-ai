using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.OpenApi;

/// <summary>API-03, API-10 (T048, T068, T111): the v1 document describes the order operations, the Idempotency-Key header and the new errors.</summary>
public sealed class OrdersOpenApiTests : IAsyncLifetime
{
    private JsonNode _document = null!;

    public async ValueTask InitializeAsync()
    {
        await using var development = new ApiFactory(new ApiFactoryOptions { Environment = "Development" });
        using var client = development.CreateClient();
        _document = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("/api/v1/me/orders", "post", true, "orders:buy")]
    [InlineData("/api/v1/me/orders/{orderId}/pay", "post", true, "orders:buy")]
    [InlineData("/api/v1/orders/{orderId}/refund", "post", true, "orders:refund")]
    [InlineData("/api/v1/me/orders", "get", false, "orders:buy")]
    [InlineData("/api/v1/me/orders/{orderId}", "get", false, "orders:buy")]
    [InlineData("/api/v1/me/orders/{orderId}/cancel", "post", false, "orders:buy")]
    [InlineData("/api/v1/orders", "get", false, "orders:read")]
    [InlineData("/api/v1/orders/{orderId}", "get", false, "orders:read")]
    public void An_order_operation_is_documented_with_its_permission_and_idempotency_header(string path, string method, bool idempotent, string permission)
    {
        var operation = _document["paths"]![path]![method]!;

        operation["description"]!.GetValue<string>().ShouldContain($"Requires permission: {permission}.");
        var header = operation["parameters"]?.AsArray().FirstOrDefault(p => p!["name"]!.GetValue<string>() == "Idempotency-Key");
        if (idempotent)
        {
            header.ShouldNotBeNull();
            header["in"]!.GetValue<string>().ShouldBe("header");
            header["required"]!.GetValue<bool>().ShouldBeTrue();
            operation["responses"]!.AsObject().Select(r => r.Key).ShouldContain("409");
            operation["responses"]!.AsObject().Select(r => r.Key).ShouldContain("422");
        }
        else
        {
            header.ShouldBeNull();
        }

        foreach (var status in new[] { "401", "403", "404" })
        {
            operation["responses"]!.AsObject().Select(r => r.Key).ShouldContain(status);
        }
    }

    [Fact]
    public void The_special_error_responses_and_the_429_are_documented()
    {
        var pay = _document["paths"]!["/api/v1/me/orders/{orderId}/pay"]!["post"]!["responses"]!.AsObject().Select(r => r.Key).ToList();
        var refund = _document["paths"]!["/api/v1/orders/{orderId}/refund"]!["post"]!["responses"]!.AsObject().Select(r => r.Key).ToList();

        pay.ShouldContain("402");
        pay.ShouldContain("503");
        pay.ShouldContain("429");
        refund.ShouldContain("502");
        refund.ShouldContain("503");
    }

    [Fact]
    public void Order_schemas_never_expose_the_organizer_or_card_data()
    {
        var schemas = _document["components"]!["schemas"]!.AsObject();

        foreach (var name in new[] { "OrderResponse", "AdminOrderResponse", "OrderSummaryResponse", "AdminOrderSummaryResponse", "TicketResponse", "AdminPaymentResponse" })
        {
            schemas.Select(s => s.Key).ShouldContain(name);
            var text = schemas[name]!.ToJsonString();
            text.ShouldNotContain("tenant", Case.Insensitive);
            text.ShouldNotContain("card", Case.Insensitive);
            text.ShouldNotContain("paymentToken", Case.Insensitive);
        }

        schemas["PayOrderRequest"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["paymentToken"]);
    }
}
