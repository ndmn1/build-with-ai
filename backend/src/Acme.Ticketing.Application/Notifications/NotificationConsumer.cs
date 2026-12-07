using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Domain.Notifications;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// The <c>notifications</c> consumer (research R121). It only plans: it writes <c>notification_messages</c> rows inside the runner's
/// transaction (which also holds the consumed record) and sends nothing. Every skip becomes a <c>skipped</c> row with a fixed reason
/// code and a counter, never an exception. A recipient is stored as a reference and a mask, never the address (FR-1221).
/// </summary>
public sealed class NotificationConsumer(
    INotificationStore store,
    INotificationSettingsReader settings,
    IAttendeeContactReader attendees,
    IAlertPreferenceReader alerts,
    IOrganizerDirectory organizers,
    SoldOutTracker soldOut,
    DailyCapGate dailyCap,
    IOptions<NotificationOptions> options,
    NotificationTelemetry telemetry,
    TimeProvider clock) : IDomainEventConsumer, IToggledConsumer
{
    public const string ConsumerName = "notifications";

    private readonly TimeProvider _clock = clock;
    private readonly IOptions<NotificationOptions> _options = options;

    public string Name => ConsumerName;

    /// <summary>False while <c>Notifications:Enabled</c> is false: the host does not subscribe this consumer then.</summary>
    public bool IsEnabled => _options.Value.Enabled;

    public IReadOnlyList<string> Types { get; } =
    [
        DomainEventTypes.OrderPaid, DomainEventTypes.OrderCancelled, DomainEventTypes.OrderRefunded, DomainEventTypes.OrderExpired, DomainEventTypes.EventChanged,
    ];

    public async Task HandleAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();
        var plan = new Plan(this, envelope);
        switch (envelope.Data)
        {
            case OrderEventData order when envelope.Type == DomainEventTypes.OrderPaid:
                await PlanOrderPaidAsync(plan, order, cancellationToken);
                break;
            case OrderEventData order when envelope.Type is DomainEventTypes.OrderCancelled or DomainEventTypes.OrderRefunded or DomainEventTypes.OrderExpired:
                await soldOut.ResetAsync(order, cancellationToken);
                await PlanAlertsAsync(plan, AlertKindOf(envelope.Type), null, null, null, cancellationToken);
                break;
            case EventChangedData changed when envelope.Type == DomainEventTypes.EventChanged:
                if (changed.Kinds.Contains(EventChangeKind.Capacity))
                {
                    await soldOut.ResetRestoredAsync(changed.EventId, cancellationToken);
                }

                await PlanAlertsAsync(plan, AlertKind.EventChanged, changed.Kinds, changed.ChangedBy, null, cancellationToken);
                break;
            default:
                return;
        }

        await store.PlanAsync(plan.Rows, cancellationToken);
        foreach (var row in plan.Rows)
        {
            telemetry.RecordMessage(row.Channel, row.Status, row.Reason);
        }
    }

    private static string AlertKindOf(string type) => type switch
    {
        DomainEventTypes.OrderPaid => AlertKind.OrderPaid,
        DomainEventTypes.OrderCancelled => AlertKind.OrderCancelled,
        DomainEventTypes.OrderRefunded => AlertKind.OrderRefunded,
        DomainEventTypes.OrderExpired => AlertKind.OrderExpired,
        _ => AlertKind.EventChanged,
    };

    private async Task PlanOrderPaidAsync(Plan plan, OrderEventData order, CancellationToken cancellationToken)
    {
        if (!await organizers.IsActiveAsync(plan.Envelope.TenantId, cancellationToken))
        {
            plan.Skip(NotificationKinds.OrderPaid, ChannelRules.Email, RecipientKinds.Attendee, order.OrderId.ToString(), null, ReasonCodes.OrganizerSuspended);
            return;
        }

        var current = await settings.GetAsync(cancellationToken);
        if (!current.Enabled)
        {
            plan.Skip(NotificationKinds.OrderPaid, ChannelRules.Email, RecipientKinds.Attendee, order.OrderId.ToString(), null, ReasonCodes.NotificationsOff);
            return;
        }

        await PlanConfirmationAsync(plan, order, current, cancellationToken);
        await PlanAlertsAsync(plan, AlertKind.OrderPaid, null, null, null, cancellationToken);
        foreach (var ticketType in await soldOut.NewlySoldOutAsync(order, cancellationToken))
        {
            await PlanAlertsAsync(plan, AlertKind.SoldOut, null, null, ticketType.TicketTypeId, cancellationToken);
        }
    }

    private async Task PlanConfirmationAsync(Plan plan, OrderEventData order, NotificationSettingsView current, CancellationToken cancellationToken)
    {
        var orderRef = order.OrderId.ToString();
        var contact = await attendees.GetAsync(order.OrderId, cancellationToken);
        foreach (var channel in new[] { ChannelRules.Email, ChannelRules.Sms })
        {
            var enabled = channel == ChannelRules.Email ? current.AttendeeEmail : current.AttendeeSms;
            var address = channel == ChannelRules.Email ? contact?.Email : contact?.Phone;
            var valid = channel == ChannelRules.Email ? Domain.Orders.Order.IsValidEmail(address) : ChannelRules.IsE164(address);
            var mask = ContactMask.For(channel, address);
            if (contact is null)
            {
                plan.Skip(NotificationKinds.OrderPaid, channel, RecipientKinds.Attendee, orderRef, null, ReasonCodes.DataErased);
            }
            else if (!enabled)
            {
                plan.Skip(NotificationKinds.OrderPaid, channel, RecipientKinds.Attendee, orderRef, mask, ReasonCodes.ChannelOff);
            }
            else if (!valid)
            {
                plan.Skip(NotificationKinds.OrderPaid, channel, RecipientKinds.Attendee, orderRef, mask, ReasonCodes.NoContact);
            }
            else
            {
                await plan.QueueAsync(NotificationKinds.OrderPaid, channel, RecipientKinds.Attendee, orderRef, mask, null, dailyCap, cancellationToken);
            }
        }
    }

    private async Task PlanAlertsAsync(
        Plan plan, string alertKind, IReadOnlyList<string>? changedKinds, string? actor, Guid? ticketTypeId, CancellationToken cancellationToken)
    {
        if (ticketTypeId is null && !await IsPlanningEnabledAsync(plan, cancellationToken))
        {
            return;
        }

        foreach (var user in await alerts.ListAsync(cancellationToken))
        {
            if (actor is not null && string.Equals(user.UserId, actor, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var subscription in user.Subscriptions.Where(s => s.Kind == alertKind && Matches(s, changedKinds)))
            {
                var address = user.AddressFor(subscription.Channel);
                var kind = NotificationKinds.Alert(alertKind);
                var mask = ContactMask.For(subscription.Channel, address);
                if (string.IsNullOrWhiteSpace(address))
                {
                    plan.Skip(kind, subscription.Channel, RecipientKinds.User, user.UserId, mask, ReasonCodes.NoContact, ticketTypeId);
                }
                else
                {
                    await plan.QueueAsync(kind, subscription.Channel, RecipientKinds.User, user.UserId, mask, ticketTypeId, dailyCap, cancellationToken);
                }
            }
        }
    }

    /// <summary>Alerts of events other than a paid order check the organizer and the switch here (the paid order did it already).</summary>
    private async Task<bool> IsPlanningEnabledAsync(Plan plan, CancellationToken cancellationToken)
    {
        if (plan.Envelope.Type == DomainEventTypes.OrderPaid)
        {
            return true;
        }

        if (!await organizers.IsActiveAsync(plan.Envelope.TenantId, cancellationToken))
        {
            telemetry.RecordMessage(ChannelRules.Email, NotificationStatus.Skipped, ReasonCodes.OrganizerSuspended);
            return false;
        }

        if (!(await settings.GetAsync(cancellationToken)).Enabled)
        {
            telemetry.RecordMessage(ChannelRules.Email, NotificationStatus.Skipped, ReasonCodes.NotificationsOff);
            return false;
        }

        return true;
    }

    private static bool Matches(AlertSubscriptionView subscription, IReadOnlyList<string>? changedKinds) =>
        changedKinds is null || subscription.ChangeKinds.Count == 0 || subscription.ChangeKinds.Any(changedKinds.Contains);

    /// <summary>The rows of one delivery, built with the clock and options of the consumer.</summary>
    private sealed class Plan(NotificationConsumer owner, MessageEnvelope envelope)
    {
        public MessageEnvelope Envelope { get; } = envelope;

        public List<NotificationMessage> Rows { get; } = [];

        public void Skip(string kind, string channel, string recipientKind, string recipientRef, string? mask, string reason, Guid? ticketTypeId = null) =>
            Add(kind, channel, recipientKind, recipientRef, mask, ticketTypeId, NotificationStatus.Skipped, reason);

        public async Task QueueAsync(
            string kind, string channel, string recipientKind, string recipientRef, string? mask, Guid? ticketTypeId, DailyCapGate cap, CancellationToken cancellationToken)
        {
            if (await cap.TryAdmitAsync(cancellationToken))
            {
                Add(kind, channel, recipientKind, recipientRef, mask, ticketTypeId, NotificationStatus.Queued, null);
            }
            else
            {
                Add(kind, channel, recipientKind, recipientRef, mask, ticketTypeId, NotificationStatus.Skipped, ReasonCodes.DailyCap);
            }
        }

        private void Add(string kind, string channel, string recipientKind, string recipientRef, string? mask, Guid? ticketTypeId, string status, string? reason)
        {
            var now = owner._clock.GetUtcNow();
            var key = NotificationTransitions.DedupeKey(kind, recipientKind, recipientRef, channel, ticketTypeId);
            if (Rows.Exists(r => r.DedupeKey == key))
            {
                return;
            }

            Rows.Add(new NotificationMessage(
                Guid.CreateVersion7(), Envelope.TenantId, Envelope.MessageId, kind, channel, recipientKind, recipientRef, mask ?? "***", key, null, status, 0, now, reason, now, null,
                now.AddHours(owner._options.Value.MessageTtlHours)));
        }
    }
}
