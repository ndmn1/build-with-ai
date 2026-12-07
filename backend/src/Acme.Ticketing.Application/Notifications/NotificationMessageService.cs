using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Domain.Orders;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>The organizer's message log, test messages and retries (feature 012 US4, FR-1220, FR-1222).</summary>
public interface INotificationMessageService
{
    Task<PagedResult<NotificationMessageResponse>> ListAsync(NotificationListQuery query, CancellationToken cancellationToken);

    Task<NotificationMessageResponse> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Queues a test message (<c>kind: test</c>) the dispatcher sends; counted toward the daily cap.</summary>
    Task<NotificationMessageResponse> QueueTestAsync(QueueTestMessageCommand command, CancellationToken cancellationToken);

    /// <summary>Asks for a <c>failed</c> message to be tried again; any other status is <see cref="NotificationNotRetryableException"/>.</summary>
    Task<NotificationMessageResponse> RetryAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class NotificationMessageService(
    INotificationStore store,
    INotificationSettingsReader settings,
    ChannelRegistry channels,
    DailyCapGate dailyCap,
    ITenantContext tenant,
    IUnitOfWork unitOfWork,
    IOptions<NotificationOptions> options,
    TimeProvider clock) : INotificationMessageService
{
    public async Task<PagedResult<NotificationMessageResponse>> ListAsync(NotificationListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (items, total) = await store.ListAsync(query, cancellationToken);
        return new PagedResult<NotificationMessageResponse>([.. items.Select(m => m.ToResponse())], query.Page, query.PageSize, total);
    }

    public async Task<NotificationMessageResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        (await store.GetAsync(id, cancellationToken) ?? throw NotFoundException.For("notification message", id)).ToResponse();

    /// <summary>
    /// Checks the channel has a sender and the address suits it (400) → refuses with <see cref="NotificationsOffException"/> while notifications are off
    /// for the organizer or the service (422) → in one transaction counts the message toward the daily cap and plans it: <c>queued</c> with the
    /// address kept only for the test, or <c>skipped</c> with reason <c>daily-cap</c> and no address when the cap is reached (as the consumer does).
    /// </summary>
    public async Task<NotificationMessageResponse> QueueTestAsync(QueueTestMessageCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var channel = command.Channel?.Trim() ?? string.Empty;
        var to = command.To?.Trim() ?? string.Empty;
        if (!channels.IsRegistered(channel))
        {
            throw new DomainValidationException("channel", $"Channel must be one of: {string.Join(", ", channels.Channels)}.");
        }

        if (!IsAddressFor(channel, to))
        {
            throw new DomainValidationException("to", channel == ChannelRules.Sms ? "To must be a phone number in E.164 form: + and 8 to 15 digits." : "To must be a valid email address.");
        }

        if (!options.Value.Enabled || !(await settings.GetAsync(cancellationToken)).Enabled)
        {
            throw new NotificationsOffException();
        }

        var now = Entity.UtcMicroseconds(clock.GetUtcNow());
        var id = Guid.CreateVersion7();
        var mask = ContactMask.For(channel, to) ?? "***";
        return await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var admitted = await dailyCap.TryAdmitAsync(ct);
                var row = new NotificationMessage(
                    id,
                    tenant.TenantId,
                    null,
                    NotificationKinds.Test,
                    channel,
                    RecipientKinds.Address,
                    mask,
                    mask,
                    NotificationTransitions.DedupeKey(NotificationKinds.Test, RecipientKinds.Address, id.ToString("D"), channel),
                    admitted ? to : null,
                    admitted ? NotificationStatus.Queued : NotificationStatus.Skipped,
                    0,
                    now,
                    admitted ? null : ReasonCodes.DailyCap,
                    now,
                    null,
                    now.AddHours(options.Value.MessageTtlHours));
                await store.PlanAsync([row], ct);
                return row.ToResponse();
            },
            cancellationToken);
    }

    public async Task<NotificationMessageResponse> RetryAsync(Guid id, CancellationToken cancellationToken)
    {
        var message = await store.GetAsync(id, cancellationToken) ?? throw NotFoundException.For("notification message", id);
        if (!NotificationTransitions.CanRetry(message.Status))
        {
            throw NotRetryable(message.Status);
        }

        var now = Entity.UtcMicroseconds(clock.GetUtcNow());
        if (!await store.RetryAsync(id, now, now.AddHours(options.Value.MessageTtlHours), cancellationToken))
        {
            // Lost a race with another retry (or the row moved on): the message is not failed any more.
            var current = await store.GetAsync(id, cancellationToken) ?? throw NotFoundException.For("notification message", id);
            throw NotRetryable(current.Status);
        }

        return (await store.GetAsync(id, cancellationToken) ?? throw NotFoundException.For("notification message", id)).ToResponse();
    }

    private static NotificationNotRetryableException NotRetryable(string status) =>
        new($"Only a failed message can be retried; this one is {status}.") { Status = status };

    private static bool IsAddressFor(string channel, string to) => channel switch
    {
        ChannelRules.Email => Order.IsValidEmail(to),
        ChannelRules.Sms => ChannelRules.IsE164(to),
        _ => false,
    };
}
