using System.Diagnostics;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Domain.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>What one pass of the dispatcher did; the hosting service logs it (the Application layer does not log).</summary>
public sealed record DispatchResult(int Claimed, int Sent, int Retried, int Failed, int Released, int Faulted)
{
    public static DispatchResult None { get; } = new(0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Sends the planned messages (research R123, FR-1215 to FR-1217). One pass claims due rows of the channels whose breaker is not
/// open, then per row, in the row's organizer scope: checks expiry, the organizer and the switch, reads the address now, renders
/// now, and sends through the channel's <see cref="INotificationSender"/> under the send timeout. Outcomes: sent; transient failure
/// retries after <c>RetryBaseSeconds × 2^(attempts−1)</c> (±20 %, capped) and fails at <c>MaxAttempts</c>; a permanent failure fails
/// at once. A failure that opens the breaker, and any row the open breaker refuses, does not use up an attempt, so an outage of any
/// length leaves messages waiting and unharmed until <c>expires_at</c>.
/// </summary>
public sealed class NotificationDispatcher(
    ITenantScopeFactory tenantScopes,
    IServiceScopeFactory plainScopes,
    IChannelBreaker breaker,
    TemplateRenderer renderer,
    IOptions<NotificationOptions> options,
    NotificationTelemetry telemetry,
    TimeProvider clock,
    Func<double>? jitter = null)
{
    public const string ActivitySourceName = NotificationTelemetry.MeterName;

    private static readonly ActivitySource Source = new(ActivitySourceName);

    private readonly Func<double> _jitter = jitter ?? (() => 0.8 + (Random.Shared.NextDouble() * 0.4));

    /// <summary>Claims and processes one batch. Never throws for a failing row; cancellation (shutdown) propagates.</summary>
    public async Task<DispatchResult> DispatchOnceAsync(string workerId, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        IReadOnlyList<NotificationMessage> rows;
        await using (var scope = plainScopes.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<INotificationStore>();
            var channels = scope.ServiceProvider.GetServices<INotificationSender>().Select(s => s.Channel).Distinct(StringComparer.Ordinal).ToList();
            foreach (var channel in channels)
            {
                telemetry.SetBreakerState(channel, (int)breaker.State(channel));
            }

            var open = channels.Where(c => breaker.State(c) != ChannelBreakerState.Open).ToList();
            var now = clock.GetUtcNow();
            rows = open.Count == 0 ? [] : await store.ClaimDueAsync(settings.DispatchBatchSize, open, now, workerId, settings.ClaimSeconds, cancellationToken);
            foreach (var pair in await store.QueueDepthAsync(now, cancellationToken))
            {
                telemetry.SetQueueDepth(pair.Key, pair.Value);
            }
        }

        var results = new List<Step>();
        await Parallel.ForEachAsync(
            rows,
            new ParallelOptions { MaxDegreeOfParallelism = settings.Concurrency, CancellationToken = cancellationToken },
            async (row, token) =>
            {
                var step = await ProcessAsync(row, token);
                lock (results)
                {
                    results.Add(step);
                }
            });
        foreach (var channel in rows.Select(r => r.Channel).Distinct(StringComparer.Ordinal))
        {
            telemetry.SetBreakerState(channel, (int)breaker.State(channel));
        }

        return new DispatchResult(
            rows.Count,
            results.Count(s => s == Step.Sent),
            results.Count(s => s == Step.Retried),
            results.Count(s => s == Step.Failed),
            results.Count(s => s == Step.Released),
            results.Count(s => s == Step.Faulted));
    }

    private async Task<Step> ProcessAsync(NotificationMessage row, CancellationToken cancellationToken)
    {
        using var activity = Source.StartActivity("notifications.send");
        activity?.SetTag("notifications.channel", row.Channel);
        activity?.SetTag("notifications.kind", row.Kind);
        try
        {
            return await tenantScopes.RunAsync(row.TenantId, row.EventMessageId?.ToString() ?? row.Id.ToString(), provider => AttemptAsync(provider, row, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // One row's failure must not stop the batch; its claim expires and it is tried again.
        catch (Exception)
#pragma warning restore CA1031
        {
            return Step.Faulted;
        }
    }

    private async Task<Step> AttemptAsync(IServiceProvider provider, NotificationMessage row, CancellationToken cancellationToken)
    {
        var store = provider.GetRequiredService<INotificationStore>();
        var now = clock.GetUtcNow();
        if (now >= row.ExpiresAt)
        {
            return await FailAsync(store, row, ReasonCodes.Expired, row.Attempts, cancellationToken);
        }

        if (!await provider.GetRequiredService<IOrganizerDirectory>().IsActiveAsync(row.TenantId, cancellationToken))
        {
            return await FailAsync(store, row, ReasonCodes.OrganizerSuspended, row.Attempts, cancellationToken);
        }

        var settings = await provider.GetRequiredService<INotificationSettingsReader>().GetAsync(cancellationToken);
        if (!settings.Enabled)
        {
            return await FailAsync(store, row, ReasonCodes.NotificationsOff, row.Attempts, cancellationToken);
        }

        var sender = provider.GetServices<INotificationSender>().FirstOrDefault(s => string.Equals(s.Channel, row.Channel, StringComparison.Ordinal));
        if (sender is null)
        {
            return await FailAsync(store, row, ReasonCodes.ProviderRejected, row.Attempts, cancellationToken);
        }

        var (address, missing) = await ResolveAddressAsync(provider, row, cancellationToken);
        if (address is null)
        {
            return await FailAsync(store, row, missing!, row.Attempts, cancellationToken);
        }

        var model = await BuildModelAsync(provider.GetRequiredService<INotificationContentReader>(), row, settings, cancellationToken);
        if (model is null)
        {
            return await FailAsync(store, row, ReasonCodes.DataErased, row.Attempts, cancellationToken);
        }

        var rendered = renderer.Render(row.Kind, row.Channel, row.TenantId, settings.Language, model);
        if (!breaker.TryAcquire(row.Channel))
        {
            await store.ReleaseAsync(row.Id, now.AddSeconds(options.Value.BreakerOpenSeconds), cancellationToken);
            return Step.Released;
        }

        var message = new OutgoingMessage(row.Id, row.Channel, address, settings.SenderName, settings.ReplyTo, settings.SmsSenderId, rendered.Subject, rendered.Text, rendered.Html);
        var outcome = await SendAsync(sender, message, cancellationToken);
        return await RecordOutcomeAsync(store, row, outcome, cancellationToken);
    }

    private async Task<SendOutcome> SendAsync(INotificationSender sender, OutgoingMessage message, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.SendTimeoutSeconds));
        var started = Stopwatch.GetTimestamp();
        SendOutcome outcome;
        try
        {
            outcome = await sender.SendAsync(message, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            outcome = SendOutcome.Transient(ReasonCodes.Timeout);
        }
#pragma warning disable CA1031 // A sender that throws is a failed provider call, not a crash of the batch.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            outcome = SendOutcome.Transient(ReasonCodes.ProviderUnavailable, exception.GetType().Name);
        }

        telemetry.RecordSend(message.Channel, outcome switch { SendSucceeded => "sent", SendTransient => "transient", _ => "permanent" }, Stopwatch.GetElapsedTime(started));
        return outcome;
    }

    private async Task<Step> RecordOutcomeAsync(INotificationStore store, NotificationMessage row, SendOutcome outcome, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        switch (outcome)
        {
            case SendSucceeded:
                breaker.RecordSuccess(row.Channel);
                await store.UpdateAsync(row.Id, new NotificationUpdate(NotificationStatus.Sent, row.Attempts + 1, now, null, now), cancellationToken);
                telemetry.RecordMessage(row.Channel, NotificationStatus.Sent, null);
                return Step.Sent;
            case SendPermanent permanent:
                breaker.RecordSuccess(row.Channel); // the provider answered; the message is the problem
                return await FailAsync(store, row, ReasonText(permanent.Reason, permanent.Detail), row.Attempts + 1, cancellationToken);
            case SendTransient transient:
                breaker.RecordFailure(row.Channel);
                var burns = breaker.State(row.Channel) != ChannelBreakerState.Open;
                var attempts = row.Attempts + (burns ? 1 : 0);
                if (burns && attempts >= options.Value.MaxAttempts)
                {
                    return await FailAsync(store, row, ReasonCodes.AttemptsExhausted, attempts, cancellationToken);
                }

                var reason = ReasonText(transient.Reason, transient.Detail);
                await store.UpdateAsync(row.Id, new NotificationUpdate(NotificationStatus.Retrying, attempts, now + Gap(Math.Max(attempts, 1)), reason, null), cancellationToken);
                telemetry.RecordMessage(row.Channel, NotificationStatus.Retrying, transient.Reason);
                return Step.Retried;
            default:
                return Step.Faulted;
        }
    }

    private async Task<Step> FailAsync(INotificationStore store, NotificationMessage row, string reason, int attempts, CancellationToken cancellationToken)
    {
        await store.UpdateAsync(row.Id, new NotificationUpdate(NotificationStatus.Failed, attempts, clock.GetUtcNow(), reason, null), cancellationToken);
        telemetry.RecordMessage(row.Channel, NotificationStatus.Failed, reason.Split(':')[0]);
        return Step.Failed;
    }

    private static string ReasonText(string reason, string? detail) =>
        string.IsNullOrWhiteSpace(detail) ? reason : ReasonMask.Sanitize($"{reason}: {detail}");

    private TimeSpan Gap(int attempts)
    {
        var settings = options.Value;
        var exponent = Math.Clamp(attempts - 1, 0, 30);
        var seconds = Math.Min(settings.RetryBaseSeconds * (double)(1L << exponent) * _jitter(), settings.RetryMaxSeconds);
        return TimeSpan.FromSeconds(seconds);
    }

    private static async Task<(string? Address, string? Missing)> ResolveAddressAsync(IServiceProvider provider, NotificationMessage row, CancellationToken cancellationToken)
    {
        switch (row.RecipientKind)
        {
            case RecipientKinds.Attendee when Guid.TryParse(row.RecipientRef, out var orderId):
                var contact = await provider.GetRequiredService<IAttendeeContactReader>().GetAsync(orderId, cancellationToken);
                if (contact is null)
                {
                    return (null, ReasonCodes.DataErased);
                }

                return Present(row.Channel == ChannelRules.Email ? contact.Email : contact.Phone);
            case RecipientKinds.User:
                var user = await provider.GetRequiredService<IAlertPreferenceReader>().GetAsync(row.RecipientRef, cancellationToken);
                return user is null ? (null, ReasonCodes.NoContact) : Present(user.AddressFor(row.Channel));
            case RecipientKinds.Address:
                return Present(row.ToAddress);
            default:
                return (null, ReasonCodes.NoContact);
        }
    }

    private static (string? Address, string? Missing) Present(string? address) =>
        string.IsNullOrWhiteSpace(address) ? (null, ReasonCodes.NoContact) : (address, null);

    private static async Task<TemplateModel?> BuildModelAsync(INotificationContentReader content, NotificationMessage row, NotificationSettingsView settings, CancellationToken cancellationToken)
    {
        if (row.Kind == NotificationKinds.Test)
        {
            return new TemplateModel(settings.SenderName ?? "Your organizer", null, null, null, null, null, null, null, null, null);
        }

        if (row.Kind == NotificationKinds.OrderPaid)
        {
            var order = Guid.TryParse(row.RecipientRef, out var orderId) ? await content.GetOrderAsync(orderId, cancellationToken) : null;
            return order is null ? null : OrderModel(order);
        }

        var source = row.EventMessageId is { } id ? await content.GetSourceEventAsync(id, cancellationToken) : null;
        switch (source?.Data)
        {
            case OrderEventData data when row.Kind == NotificationKinds.Alert(AlertKind.SoldOut):
                var ticketTypeId = TicketTypeOf(row.DedupeKey);
                var typeName = ticketTypeId is { } t ? await content.GetTicketTypeNameAsync(t, cancellationToken) : null;
                var soldEvent = await content.GetEventAsync(data.EventId, cancellationToken);
                return soldEvent is null ? null : EventModel(soldEvent, null, typeName ?? "A ticket type", null);
            case OrderEventData data:
                var detail = await content.GetOrderAsync(data.OrderId, cancellationToken);
                if (detail is not null)
                {
                    return OrderModel(detail);
                }

                var fallbackEvent = await content.GetEventAsync(data.EventId, cancellationToken);
                return fallbackEvent is null ? null : EventModel(fallbackEvent, data.OrderId.ToString()[..8], null, null);
            case EventChangedData changed:
                var changedEvent = await content.GetEventAsync(changed.EventId, cancellationToken);
                return changedEvent is null ? null : EventModel(changedEvent, null, null, changed.Kinds);
            default:
                return null;
        }
    }

    private static TemplateModel OrderModel(OrderContent order) =>
        new(order.Event.OrganizerName, order.Event.Title, order.Event.StartsAt, order.Event.EndsAt, order.Event.TimeZoneId, order.Event.VenueName, order.Reference, order.Tickets, null, null);

    private static TemplateModel EventModel(EventContent value, string? orderReference, string? ticketTypeName, IReadOnlyList<string>? changes) =>
        new(value.OrganizerName, value.Title, value.StartsAt, value.EndsAt, value.TimeZoneId, value.VenueName, orderReference, null, ticketTypeName, changes);

    /// <summary>The ticket type is the last segment of a sold-out dedupe key (<c>…:channel:&lt;ticketTypeId&gt;</c>).</summary>
    private static Guid? TicketTypeOf(string dedupeKey)
    {
        var last = dedupeKey[(dedupeKey.LastIndexOf(':') + 1)..];
        return Guid.TryParse(last, out var id) ? id : null;
    }

    private enum Step
    {
        Sent,
        Retried,
        Failed,
        Released,
        Faulted,
    }
}
