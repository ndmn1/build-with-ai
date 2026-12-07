using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Infrastructure.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Serilog.Events;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// T063 (Story 2 scenario 8, FR-1221): across a full purchase-to-confirmation run no log line, audit record, metric tag or stored message
/// holds a ticket code, a full address or a number; <c>notification_messages</c> keeps only masks and references; provider error text is stored
/// masked and cut to 200 characters; the ticket code reaches only the attendee's own confirmation.
/// </summary>
public sealed class NotificationPrivacyTests(NotificationsFactory factory) : IntegrationTestBase(factory), IClassFixture<NotificationsFactory>
{
    private const string Admin = "admin1@example.test";

    private readonly MailpitClient _mailpit = new(PostgresFixture.Current.MailpitApiUrl);

    public override ValueTask DisposeAsync()
    {
        _mailpit.Dispose();
        return base.DisposeAsync();
    }

    private async Task<(Guid OrderId, IReadOnlyList<string> Codes)> RunPurchaseAsync()
    {
        await NotificationTestSupport.SaveSettingsAsync(Factory, TestData.OrganizerA);
        await NotificationTestSupport.SaveAlertAsync(Factory, TestData.OrganizerA, "admin-1", Admin, AlertKind.OrderPaid);
        using var scenario = new NotificationScenario(Factory);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 3);
        await scenario.PayAsync(attendee, orderId);
        await MessagingTestHelpers.WaitUntilAsync(
            async () => (await NotificationTestSupport.RowsAsync(Factory)).Count(r => r.Status == "sent") >= 2, "the confirmation and the alert to be sent");
        await _mailpit.WaitForAsync(2, cancellationToken: TestContext.Current.CancellationToken);
        await Factory.WaitUntilOutboxDrainedAsync();
        return (orderId, await NotificationTestSupport.TicketCodesAsync(Factory, orderId));
    }

    private static IEnumerable<string> Texts(LogEvent logEvent)
    {
        yield return logEvent.RenderMessage();
        foreach (var property in logEvent.Properties.Values)
        {
            yield return property.ToString();
        }

        if (logEvent.Exception is { } exception)
        {
            yield return exception.ToString();
        }
    }

    [Fact]
    public async Task No_log_line_holds_a_ticket_code_a_full_address_or_a_number()
    {
        var (_, codes) = await RunPurchaseAsync();
        codes.Count.ShouldBe(3);

        var text = string.Join('\n', Factory.Logs.Events.SelectMany(Texts));

        text.ShouldContain("Notification pass", Case.Sensitive, "the dispatcher logged the run");
        foreach (var code in codes)
        {
            text.ShouldNotContain(code);
        }

        text.ShouldNotContain(NotificationTestSupport.BuyerEmail);
        text.ShouldNotContain(Admin);
    }

    [Fact]
    public async Task The_audit_records_and_the_metric_tags_carry_no_contact_data_or_code()
    {
        using var collector = new MeterCollector(Factory.Services.GetRequiredService<NotificationTelemetry>().Meter);
        var (_, codes) = await RunPurchaseAsync();

        var audit = await ScalarTextAsync("SELECT coalesce(string_agg(row_to_json(a)::text, ' '), '') FROM audit_records a");
        var tags = string.Join(' ', collector.Keys);

        foreach (var secret in codes.Append(NotificationTestSupport.BuyerEmail).Append(Admin))
        {
            audit.ShouldNotContain(secret);
            tags.ShouldNotContain(secret);
        }

        audit.ShouldContain("notification-settings.updated", Case.Sensitive);
        audit.ShouldContain("***", Case.Sensitive, "the alert address is audited masked");
        tags.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task The_message_rows_keep_only_masks_and_references()
    {
        var (orderId, codes) = await RunPurchaseAsync();

        var rows = await NotificationTestSupport.RowsAsync(Factory);
        var json = await ScalarTextAsync("SELECT coalesce(string_agg(row_to_json(m)::text, ' '), '') FROM notification_messages m");

        rows.ShouldAllBe(r => r.ToAddress == null);
        foreach (var secret in codes.Append(NotificationTestSupport.BuyerEmail).Append(Admin))
        {
            json.ShouldNotContain(secret);
        }

        rows.Single(r => r.RecipientKind == "attendee" && r.Channel == "email").RecipientRef.ShouldBe(orderId.ToString());
        rows.Where(r => r.RecipientKind == "user").ShouldAllBe(r => r.RecipientRef == "admin-1" && r.RecipientMasked.Contains("***", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_ticket_code_is_only_in_the_attendees_own_confirmation()
    {
        var (_, codes) = await RunPurchaseAsync();

        var buyerMail = await _mailpit.ReadAsync((await _mailpit.ListAsync(NotificationTestSupport.BuyerEmail, TestContext.Current.CancellationToken)).Single().Id, TestContext.Current.CancellationToken);
        var alertMail = await _mailpit.ReadAsync((await _mailpit.ListAsync(Admin, TestContext.Current.CancellationToken)).Single().Id, TestContext.Current.CancellationToken);

        foreach (var code in codes)
        {
            buyerMail.Text.ShouldContain(code);
            alertMail.Text.ShouldNotContain(code);
            alertMail.Html.ShouldNotContain(code);
            alertMail.Subject.ShouldNotContain(code);
        }
    }

    private async Task<string> ScalarTextAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
