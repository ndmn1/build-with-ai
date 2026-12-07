using System.Diagnostics;
using System.Net;
using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// T062 (SC-1203, SC-1204, SC-1209): with the SMTP provider cut or black-holed by a fault proxy in front of Mailpit, every purchase, payment,
/// cancellation, refund and check-in answers as usual; the confirmation waits as <c>retrying</c>, readiness is <c>Degraded</c> but the service
/// stays ready; after <c>Restore()</c> the confirmation arrives once; and an outage longer than the retry gaps does not use up the attempts
/// while the breaker is open.
/// </summary>
public sealed class NotificationOutageTests : IAsyncLifetime
{
    private readonly List<IAsyncDisposable> _disposables = [];
    private TcpFaultProxy _proxy = null!;
    private ApiFactory _factory = null!;
    private MailpitClient _mailpit = null!;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _mailpit?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        foreach (var disposable in _disposables)
        {
            await disposable.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    private async Task StartAsync(params (string Key, string? Value)[] more)
    {
        await PostgresFixture.Current.EnsureMailpitAsync();
        _proxy = new TcpFaultProxy("127.0.0.1", PostgresFixture.Current.MailpitSmtpPort);
        _disposables.Add(_proxy);
        _factory = NotificationTestSupport.NewFactory(NotificationTestSupport.Settings(_proxy.Port, more));
        _factory.CreateClient().Dispose();
        await _factory.ResetDatabaseAsync();
        _mailpit = new MailpitClient(PostgresFixture.Current.MailpitApiUrl);
        await NotificationTestSupport.SaveSettingsAsync(_factory, TestData.OrganizerA);
    }

    private async Task<NotificationMessageRowView> ConfirmationAsync(Guid orderId) =>
        (await NotificationTestSupport.RowsAsync(_factory)).Where(r => r.RecipientRef == orderId.ToString() && r.Channel == "email").Select(r => new NotificationMessageRowView(r.Status, r.Attempts, r.Reason)).SingleOrDefault() ?? new NotificationMessageRowView("none", 0, null);

    private sealed record NotificationMessageRowView(string Status, int Attempts, string? Reason);

    private async Task<HealthStatus> HealthAsync() =>
        (await _factory.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(r => r.Name == "notifications", TestContext.Current.CancellationToken)).Entries["notifications"].Status;

    /// <summary>Runs every business call the spec names against the host and asserts its usual answer; returns the two paid orders.</summary>
    private async Task<(Guid First, Guid Second)> UseTheServiceAsync(NotificationScenario scenario)
    {
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var attendee = scenario.Attendee();

        var first = await scenario.PlaceAsync(attendee, eventId, typeId, 1, "first@example.test");
        await scenario.PayAsync(attendee, first);

        var cancelled = await scenario.PlaceAsync(attendee, eventId, typeId, 1);
        (await scenario.CancelResponseAsync(attendee, cancelled)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var second = await scenario.PlaceAsync(attendee, eventId, typeId, 1, "second@example.test");
        await scenario.PayAsync(attendee, second);
        (await scenario.RefundResponseAsync(second)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var (liveEvent, liveType) = await scenario.ArrangeLiveAsync();
        var ticketOrder = await OrderTestHelpers.InsertOrderAsync(
            _factory.ConnectionString, TestData.OrganizerA, liveEvent, "attendee-9", "paid", [new OrderTestHelpers.LineSpec(liveType, 1)], tickets: true);
        var code = (await NotificationTestSupport.TicketCodesAsync(_factory, ticketOrder)).Single();
        (await scenario.CheckInResponseAsync(liveEvent, code)).StatusCode.ShouldBe(HttpStatusCode.Created);
        return (first, second);
    }

    [Fact]
    public async Task With_the_provider_cut_every_request_answers_as_usual_and_the_confirmation_arrives_once_after_restore()
    {
        await StartAsync(("Notifications:BreakerFailures", "2"), ("Notifications:SendTimeoutSeconds", "2"), ("Notifications:ClaimSeconds", "10"));
        using var scenario = new NotificationScenario(_factory);
        _proxy.Cut();

        var (first, second) = await UseTheServiceAsync(scenario);

        await MessagingTestHelpers.WaitUntilAsync(async () => (await ConfirmationAsync(first)).Status == "retrying", "the first confirmation to be retrying");
        await MessagingTestHelpers.WaitUntilAsync(async () => await HealthAsync() == HealthStatus.Degraded, "notifications health to be Degraded");
        using var client = _factory.CreateClient();
        (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _mailpit.CountAsync(cancellationToken: TestContext.Current.CancellationToken)).ShouldBe(0);

        _proxy.Restore();

        await MessagingTestHelpers.WaitUntilAsync(
            async () => (await ConfirmationAsync(first)).Status == "sent" && (await ConfirmationAsync(second)).Status == "sent", "both confirmations to be sent", TimeSpan.FromSeconds(60));
        (await _mailpit.CountAsync("first@example.test", TestContext.Current.CancellationToken)).ShouldBe(1);
        (await _mailpit.CountAsync("second@example.test", TestContext.Current.CancellationToken)).ShouldBe(1);
        await MessagingTestHelpers.WaitUntilAsync(async () => await HealthAsync() == HealthStatus.Healthy, "notifications health to recover");
    }

    [Fact]
    public async Task With_the_provider_black_holed_a_request_does_not_wait_for_it_and_the_message_is_sent_after_restore()
    {
        await StartAsync(("Notifications:BreakerFailures", "2"), ("Notifications:SendTimeoutSeconds", "1"), ("Notifications:ClaimSeconds", "10"));
        using var scenario = new NotificationScenario(_factory);
        _proxy.BlackHole();
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 1, "hole@example.test");

        var watch = Stopwatch.StartNew();
        await scenario.PayAsync(attendee, orderId);
        watch.Stop();

        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5), "the provider is never on the request path");
        await MessagingTestHelpers.WaitUntilAsync(async () => (await ConfirmationAsync(orderId)).Status == "retrying", "the confirmation to be retrying");
        _proxy.Restore();
        await MessagingTestHelpers.WaitUntilAsync(async () => (await ConfirmationAsync(orderId)).Status == "sent", "the confirmation to be sent", TimeSpan.FromSeconds(60));
        (await _mailpit.CountAsync("hole@example.test", TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    [Fact]
    public async Task An_outage_longer_than_the_retry_gaps_does_not_use_up_the_attempts_while_the_breaker_is_open()
    {
        await StartAsync(("Notifications:MaxAttempts", "2"), ("Notifications:BreakerFailures", "1"), ("Notifications:SendTimeoutSeconds", "2"), ("Notifications:ClaimSeconds", "10"));
        using var scenario = new NotificationScenario(_factory);
        using var counters = new MeterCollector(_factory.Services.GetRequiredService<NotificationTelemetry>().Meter);
        _proxy.Cut();
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 1, "long@example.test");

        await scenario.PayAsync(attendee, orderId);

        // Two attempts would exhaust a message that burned them; four failed probes show the outage outlasted them.
        await MessagingTestHelpers.WaitUntilAsync(() => Task.FromResult(counters.Value("notifications.messages", "status=retrying") >= 4), "four failed provider calls", TimeSpan.FromSeconds(60));
        var row = await ConfirmationAsync(orderId);
        row.Status.ShouldBe("retrying");
        row.Attempts.ShouldBeLessThan(2);

        _proxy.Restore();

        await MessagingTestHelpers.WaitUntilAsync(async () => (await ConfirmationAsync(orderId)).Status == "sent", "the confirmation to be sent", TimeSpan.FromSeconds(60));
        (await _mailpit.CountAsync("long@example.test", TestContext.Current.CancellationToken)).ShouldBe(1);
    }
}
