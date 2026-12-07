using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>
/// T063 (FR-1221), the provider-text rule: a failing provider's error text is stored masked and cut to 200 characters. It has its own host and no
/// shared fixture, because a second running host on the same database would also dispatch the rows.
/// </summary>
public sealed class NotificationErrorTextTests
{
    [Fact]
    public async Task Provider_error_text_is_stored_masked_and_cut_to_two_hundred_characters()
    {
        await using var failing = NotificationTestSupport.NewFactory(
            NotificationTestSupport.Settings(),
            services =>
            {
                services.RemoveAll<INotificationSender>();
                services.AddSingleton<INotificationSender>(new FailingSender());
            });
        failing.CreateClient().Dispose();
        await failing.ResetDatabaseAsync();
        await NotificationTestSupport.SaveSettingsAsync(failing, TestData.OrganizerA);
        using var scenario = new NotificationScenario(failing);
        var (eventId, typeId) = await scenario.ArrangeOnSaleAsync();
        var attendee = scenario.Attendee();
        var orderId = await scenario.PlaceAsync(attendee, eventId, typeId, 1);

        await scenario.PayAsync(attendee, orderId);

        string? reason = null;
        try
        {
            await MessagingTestHelpers.WaitUntilAsync(
                async () =>
                {
                    reason = (await NotificationTestSupport.RowsAsync(failing)).SingleOrDefault(r => r.Channel == "email" && r.RecipientRef == orderId.ToString())?.Reason;
                    return reason is not null;
                },
                "a stored provider failure");
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("rows: " + string.Join(", ", (await NotificationTestSupport.RowsAsync(failing)).Select(r => $"{r.Channel}/{r.Status}/{r.Reason}")));
        }

        reason!.Length.ShouldBeLessThanOrEqualTo(200);
        reason.ShouldNotContain(NotificationTestSupport.BuyerEmail);
        reason.ShouldNotContain("4915112345678");
        reason.ShouldStartWith("provider-unavailable");
    }

    private sealed class FailingSender : INotificationSender
    {
        public string Channel => "email";

        public Task<SendOutcome> SendAsync(OutgoingMessage message, CancellationToken cancellationToken) =>
            Task.FromResult(SendOutcome.Transient(ReasonCodes.ProviderUnavailable, $"550 {NotificationTestSupport.BuyerEmail} rejected, call +4915112345678 {new string('x', 400)}"));
    }
}
