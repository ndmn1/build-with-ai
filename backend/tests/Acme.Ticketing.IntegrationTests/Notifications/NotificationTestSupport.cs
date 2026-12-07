using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Infrastructure.Notifications;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>A host with events and notifications on (Memory transport, Mailpit email, recording SMS), whatever <c>ACME_TEST_MESSAGING</c> says.</summary>
public sealed class NotificationsFactory : ApiFactory
{
    public NotificationsFactory()
        : base(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = NotificationTestSupport.Settings() })
    {
    }
}

/// <summary>Settings, hosts and arranged data for the notification tests (feature 012 US2).</summary>
public static class NotificationTestSupport
{
    public const string BuyerEmail = "ada@example.com";

    /// <summary>
    /// Events and notifications on with the Memory transport, fast polls and retries, SMTP to Mailpit (or to <paramref name="smtpPort"/>, for
    /// a fault proxy in front of it) and the recording SMS provider. Later pairs win.
    /// </summary>
    public static Dictionary<string, string?> Settings(int? smtpPort = null, params (string Key, string? Value)[] more)
    {
        var settings = MessagingTestHelpers.MemorySettings(true);
        settings["Notifications:Enabled"] = "true";
        settings["Notifications:PollIntervalMilliseconds"] = "100";
        settings["Notifications:RetryBaseSeconds"] = "1";
        settings["Notifications:RetryMaxSeconds"] = "2";
        settings["Notifications:BreakerOpenSeconds"] = "1";
        settings["Notifications:Email:Provider"] = "Smtp";
        settings["Notifications:Email:FromAddress"] = "tickets@acme.test";
        settings["Notifications:Email:Smtp:Host"] = "127.0.0.1";
        settings["Notifications:Email:Smtp:Port"] = (smtpPort ?? PostgresFixture.Current.MailpitSmtpPort).ToString(System.Globalization.CultureInfo.InvariantCulture);
        settings["Notifications:Email:Smtp:Security"] = "None";
        settings["Notifications:Sms:Provider"] = "Recording";
        foreach (var (key, value) in more)
        {
            settings[key] = value;
        }

        return settings;
    }

    public static ApiFactory NewFactory(IReadOnlyDictionary<string, string?> settings, Action<IServiceCollection>? configure = null) =>
        new(new ApiFactoryOptions { MessagingMode = MessagingTestMode.Off, Settings = settings, ConfigureServices = configure });

    /// <summary>Saves the organizer's notification settings through the domain, in the organizer's own scope.</summary>
    public static async Task SaveSettingsAsync(
        ApiFactory factory, Guid tenantId, bool enabled = true, bool attendeeEmail = true, bool attendeeSms = false, string? senderName = "Acme Events")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        db.Add(NotificationSettings.Create(enabled, "en", senderName, null, null, attendeeEmail, attendeeSms));
        await db.SaveChangesAsync();
    }

    /// <summary>Saves an alert preference with one subscription per given kind on the email channel.</summary>
    public static async Task SaveAlertAsync(ApiFactory factory, Guid tenantId, string userId, string? email, params string[] kinds)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        db.Add(AlertPreference.Create(userId, email, null, [.. kinds.Select(k => new AlertSubscriptionRequest(k, ChannelRules.Email))]));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Inserts one message row of the organizer with the given status, due far in the future so no dispatcher picks it up, and returns its
    /// id. The recipient is stored masked only, as the consumer does.
    /// </summary>
    public static async Task<Guid> InsertMessageAsync(
        ApiFactory factory,
        Guid tenantId,
        string status,
        string kind = "alert-order-paid",
        string channel = "email",
        DateTimeOffset? createdAt = null,
        string? reason = null,
        string recipientMasked = "j***@o***.example",
        int attempts = 0)
    {
        var id = Guid.CreateVersion7();
        var at = createdAt ?? DateTimeOffset.UtcNow;
        await using var db = PostgresFixture.CreateDbContext(factory.ConnectionString, tenantId);
        db.NotificationMessages.Add(new NotificationMessageRow
        {
            Id = id,
            TenantId = tenantId,
            Kind = kind,
            Channel = channel,
            RecipientKind = "user",
            RecipientRef = "jo",
            RecipientMasked = recipientMasked,
            DedupeKey = $"{kind}:user:jo:{channel}:{id:N}",
            Status = status,
            Attempts = attempts,
            NextAttemptAt = DateTimeOffset.UtcNow.AddDays(1),
            Reason = reason,
            CreatedAt = at,
            UpdatedAt = at,
            SentAt = status == "sent" ? at : null,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(2),
        });
        await db.SaveChangesAsync();
        return id;
    }

    public static IReadOnlyList<Acme.Ticketing.Application.Notifications.OutgoingMessage> RecordedEmails(ApiFactory factory) =>
        factory.Services.GetRequiredService<RecordingSenders>().Email.Sent;

    public static async Task<IReadOnlyList<NotificationMessageRow>> RowsAsync(ApiFactory factory, Guid? tenantId = null) =>
        await MessagingTestHelpers.NotificationsAsync(factory.ConnectionString, tenantId);

    public static async Task<IReadOnlyList<string>> TicketCodesAsync(ApiFactory factory, Guid orderId)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT code FROM tickets WHERE order_id = @order ORDER BY id", connection);
        command.Parameters.AddWithValue("order", orderId);
        var codes = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            codes.Add(reader.GetString(0));
        }

        return codes;
    }
}

/// <summary>The business calls of an attendee and an organizer administrator against one host, for tests that build their own factory.</summary>
public sealed class NotificationScenario(ApiFactory factory) : IDisposable
{
    private readonly List<HttpClient> _clients = [];

    public HttpClient Attendee(int n = 1, Guid? tenantId = null) => Track(factory.CreateClient(TestTokens.Attendee(n, tenantId ?? TestData.OrganizerA)));

    public HttpClient Admin(Guid? tenantId = null) => Track(factory.CreateClient(TestTokens.AdminOf(tenantId ?? TestData.OrganizerA, "test-admin")));

    public HttpClient DoorStaff() => Track(factory.CreateClient(TestTokens.DoorStaffUser()));

    public async Task<(Guid EventId, Guid TicketTypeId)> ArrangeOnSaleAsync(int quantity = 100, Guid? tenantId = null, string title = "Spring Concert")
    {
        var eventId = await TestData.InsertEventAsync(factory.ConnectionString, tenantId, title);
        return (eventId, await TestData.InsertTicketTypeAsync(factory.ConnectionString, eventId, tenantId, quantity: quantity));
    }

    /// <summary>An event that is open now (for check-ins), with one ticket type.</summary>
    public async Task<(Guid EventId, Guid TicketTypeId)> ArrangeLiveAsync(int quantity = 100)
    {
        var eventId = await TestData.InsertEventAsync(factory.ConnectionString, null, "Live event", DateTimeOffset.UtcNow.AddHours(-1), endsAt: DateTimeOffset.UtcNow.AddHours(3));
        return (eventId, await TestData.InsertTicketTypeAsync(factory.ConnectionString, eventId, quantity: quantity));
    }

    public async Task<HttpResponseMessage> PlaceResponseAsync(HttpClient client, Guid eventId, Guid ticketTypeId, int quantity = 2, string email = NotificationTestSupport.BuyerEmail) =>
        await Post(client, "/api/v1/me/orders", new
        {
            eventId,
            buyerName = "Ada Attendee",
            buyerEmail = email,
            lines = new[] { new { ticketTypeId, quantity } },
        });

    public async Task<Guid> PlaceAsync(HttpClient client, Guid eventId, Guid ticketTypeId, int quantity = 2, string email = NotificationTestSupport.BuyerEmail)
    {
        var response = await PlaceResponseAsync(client, eventId, ticketTypeId, quantity, email);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await Read(response))["data"]!["id"]!.GetValue<Guid>();
    }

    public Task<HttpResponseMessage> PayResponseAsync(HttpClient client, Guid orderId) =>
        Post(client, $"/api/v1/me/orders/{orderId}/pay", new { paymentToken = "tok_sandbox_success" });

    public async Task PayAsync(HttpClient client, Guid orderId)
    {
        var response = await PayResponseAsync(client, orderId);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    public Task<HttpResponseMessage> CancelResponseAsync(HttpClient client, Guid orderId) => Post(client, $"/api/v1/me/orders/{orderId}/cancel", null);

    public Task<HttpResponseMessage> RefundResponseAsync(Guid orderId) => Post(Admin(), $"/api/v1/orders/{orderId}/refund", null);

    public Task<HttpResponseMessage> CheckInResponseAsync(Guid eventId, string code) =>
        Post(DoorStaff(), $"/api/v1/events/{eventId}/check-ins", new { ticketCode = code, gate = "North door" });

    public void Dispose()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }
    }

    public static async Task<JsonNode> Read(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync()) ?? throw new InvalidOperationException("Empty response body.");

    private HttpClient Track(HttpClient client)
    {
        _clients.Add(client);
        return client;
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string url, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }
}
