using Acme.Ticketing.Application.Messaging;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>What one message needs to go out (data-model.md "Application vocabulary"). <see cref="To"/> is an address or a phone number.</summary>
public sealed record OutgoingMessage(
    Guid MessageId,
    string Channel,
    string To,
    string? SenderName,
    string? ReplyTo,
    string? SmsSenderId,
    string? Subject,
    string Text,
    string? Html);

/// <summary>
/// The result of one provider call. <see cref="Reason"/> is a code of <see cref="ReasonCodes"/>; <see cref="Detail"/> is optional
/// provider text, stored masked and cut to 200 characters (research R128).
/// </summary>
public abstract record SendOutcome
{
    public static SendOutcome Sent(string? providerReference = null) => new SendSucceeded(providerReference);

    /// <summary>Worth trying again later: timeout, throttling, provider down.</summary>
    public static SendOutcome Transient(string reason, string? detail = null) => new SendTransient(reason, detail);

    /// <summary>Will never work: invalid address, sender refused.</summary>
    public static SendOutcome Permanent(string reason, string? detail = null) => new SendPermanent(reason, detail);
}

public sealed record SendSucceeded(string? ProviderReference) : SendOutcome;

public sealed record SendTransient(string Reason, string? Detail) : SendOutcome;

public sealed record SendPermanent(string Reason, string? Detail) : SendOutcome;

/// <summary>
/// One sender per channel, registered as a collection and found by <see cref="Channel"/> (FR-1213). A third channel is a new
/// implementation plus templates, with no change to the consumer or the dispatcher. It never throws for a delivery problem:
/// it maps it to <see cref="SendOutcome.Transient"/> or <see cref="SendOutcome.Permanent"/>.
/// </summary>
public interface INotificationSender
{
    /// <summary>The channel id (<c>email</c>, <c>sms</c>, ...), matching <see cref="Domain.Notifications.ChannelRules.IsChannelId"/>.</summary>
    string Channel { get; }

    Task<SendOutcome> SendAsync(OutgoingMessage message, CancellationToken cancellationToken);
}

/// <summary>The channels the registered senders serve (alert preferences are validated against them).</summary>
public sealed class ChannelRegistry(IEnumerable<INotificationSender> senders)
{
    private readonly string[] _channels = [.. senders.Select(s => s.Channel).Distinct(StringComparer.Ordinal)];

    public IReadOnlyList<string> Channels => _channels;

    public bool IsRegistered(string? channel) => channel is not null && Array.IndexOf(_channels, channel) >= 0;
}

/// <summary>One row of <c>notification_messages</c> as the consumer plans it and the dispatcher reads it. Contact data is never in it.</summary>
public sealed record NotificationMessage(
    Guid Id,
    Guid TenantId,
    Guid? EventMessageId,
    string Kind,
    string Channel,
    string RecipientKind,
    string RecipientRef,
    string RecipientMasked,
    string DedupeKey,
    string? ToAddress,
    string Status,
    int Attempts,
    DateTimeOffset NextAttemptAt,
    string? Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// A status change the dispatcher records. The store also clears the claim, and clears <c>to_address</c> when the status is
/// <c>sent</c> or <c>failed</c>.
/// </summary>
public sealed record NotificationUpdate(string Status, int Attempts, DateTimeOffset NextAttemptAt, string? Reason, DateTimeOffset? SentAt);

/// <summary>Filters and paging of the organizer's message list (FR-1218). Page is 1-based.</summary>
public sealed record NotificationListQuery(
    string? Status,
    string? Channel,
    string? Kind,
    DateTimeOffset? CreatedFrom,
    DateTimeOffset? CreatedTo,
    string SortBy,
    bool Descending,
    int Page,
    int PageSize);

/// <summary>
/// The store of messages, the daily counts and the sold-out marks. <c>PlanAsync</c>, <c>Get</c>, <c>List</c>, <c>Retry</c>, the daily
/// count and the marks run in the current organizer's tenant scope; <c>ClaimDueAsync</c>, <c>QueueDepthAsync</c> read across
/// organizers (they ignore only the tenant filter). <c>UpdateAsync</c> and <c>ReleaseAsync</c> are by row id and run in the row's tenant scope.
/// </summary>
public interface INotificationStore
{
    /// <summary>Inserts the rows; a row that exists already (same tenant, event message, dedupe key) is ignored. Returns how many were inserted.</summary>
    Task<int> PlanAsync(IReadOnlyList<NotificationMessage> messages, CancellationToken cancellationToken);

    /// <summary>
    /// Claims up to <paramref name="batchSize"/> rows of the given channels that are <c>queued</c> or <c>retrying</c>, due
    /// (<c>next_attempt_at &lt;= now</c>) and not claimed (or whose claim expired), oldest due first, with
    /// <c>FOR UPDATE SKIP LOCKED</c> and <c>claimed_until = now + claimSeconds</c>. Across organizers.
    /// </summary>
    Task<IReadOnlyList<NotificationMessage>> ClaimDueAsync(
        int batchSize,
        IReadOnlyCollection<string> channels,
        DateTimeOffset now,
        string claimedBy,
        int claimSeconds,
        CancellationToken cancellationToken);

    /// <summary>Records the outcome, clears the claim (and the test address at <c>sent</c> or <c>failed</c>).</summary>
    Task UpdateAsync(Guid id, NotificationUpdate update, CancellationToken cancellationToken);

    /// <summary>Gives the claim back without changing status or attempts, due again at <paramref name="nextAttemptAt"/> (breaker open).</summary>
    Task ReleaseAsync(Guid id, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);

    /// <summary>
    /// Administrator retry: only a <c>failed</c> row becomes <c>queued</c> with attempts 0, due <paramref name="now"/> and
    /// <c>expires_at = newExpiry</c>. False when the row is unknown or not failed.
    /// </summary>
    Task<bool> RetryAsync(Guid id, DateTimeOffset now, DateTimeOffset newExpiry, CancellationToken cancellationToken);

    Task<NotificationMessage?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<(IReadOnlyList<NotificationMessage> Items, int TotalCount)> ListAsync(NotificationListQuery query, CancellationToken cancellationToken);

    /// <summary>Rows <c>queued</c> or <c>retrying</c> and due, per channel (for the queue depth gauge). Across organizers.</summary>
    Task<IReadOnlyDictionary<string, long>> QueueDepthAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Adds one to the organizer's count for <paramref name="day"/> (UTC) when it is below <paramref name="cap"/>, atomically (one
    /// conditional upsert, retried once on a unique violation). False when the cap is reached; nothing is added then.
    /// </summary>
    Task<bool> TryIncrementDailyCountAsync(DateOnly day, int cap, CancellationToken cancellationToken);

    /// <summary>Inserts the sold-out mark of a ticket type. True only for the call that inserted it (insert wins).</summary>
    Task<bool> TryInsertSoldOutMarkAsync(Guid ticketTypeId, DateTimeOffset since, CancellationToken cancellationToken);

    Task DeleteSoldOutMarksAsync(IReadOnlyCollection<Guid> ticketTypeIds, CancellationToken cancellationToken);
}

public enum ChannelBreakerState
{
    Closed = 0,
    HalfOpen = 1,
    Open = 2,
}

/// <summary>
/// One circuit breaker per channel (research R123). The Infrastructure adapter wraps <c>CircuitBreaker</c>. <see cref="State"/> is
/// <see cref="ChannelBreakerState.Open"/> only while calls are refused: once the open period has passed it reports
/// <see cref="ChannelBreakerState.HalfOpen"/> (a probe may go), and reading it never takes the probe. <see cref="TryAcquire"/> takes it.
/// </summary>
public interface IChannelBreaker
{
    ChannelBreakerState State(string channel);

    /// <summary>True when one provider call may go ahead (closed, or the single probe of a half-open breaker).</summary>
    bool TryAcquire(string channel);

    void RecordSuccess(string channel);

    void RecordFailure(string channel);
}

/// <summary>The effective notification settings of the current organizer (defaults when nothing is stored).</summary>
public sealed record NotificationSettingsView(
    bool Enabled,
    string Language,
    string? SenderName,
    string? ReplyTo,
    string? SmsSenderId,
    bool AttendeeEmail,
    bool AttendeeSms)
{
    public static NotificationSettingsView Defaults { get; } = new(false, Domain.Notifications.NotificationSettings.DefaultLanguage, null, null, null, true, false);
}

public interface INotificationSettingsReader
{
    /// <summary>The current organizer's settings, or <see cref="NotificationSettingsView.Defaults"/>.</summary>
    Task<NotificationSettingsView> GetAsync(CancellationToken cancellationToken);
}

/// <summary>The buyer of an order as the confirmation needs them. <see cref="Phone"/> is <see langword="null"/> today: no order stores one.</summary>
public sealed record AttendeeContact(string? Email, string? Phone);

public interface IAttendeeContactReader
{
    /// <summary>The order's buyer contact, or <see langword="null"/> when the order is gone or its data was erased.</summary>
    Task<AttendeeContact?> GetAsync(Guid orderId, CancellationToken cancellationToken);
}

/// <summary>One subscription of an alert preference; empty <see cref="ChangeKinds"/> means every change kind.</summary>
public sealed record AlertSubscriptionView(string Kind, string Channel, IReadOnlyList<string> ChangeKinds);

/// <summary>An organizer user's alert preference with the addresses (read only to plan and to send; never returned by the API).</summary>
public sealed record AlertRecipient(string UserId, string? Email, string? Phone, IReadOnlyList<AlertSubscriptionView> Subscriptions)
{
    public string? AddressFor(string channel) => channel switch
    {
        Domain.Notifications.ChannelRules.Email => Email,
        Domain.Notifications.ChannelRules.Sms => Phone,
        _ => null,
    };
}

public interface IAlertPreferenceReader
{
    /// <summary>Every alert preference of the current organizer.</summary>
    Task<IReadOnlyList<AlertRecipient>> ListAsync(CancellationToken cancellationToken);

    Task<AlertRecipient?> GetAsync(string userId, CancellationToken cancellationToken);
}

/// <summary>A ticket as a message lists it. <see cref="Code"/> reaches the text of the attendee's own confirmation only.</summary>
public sealed record TicketLine(string TicketTypeName, string? Code);

/// <summary>The event facts a message shows. <see cref="TimeZoneId"/> is the venue's IANA zone (UTC when there is no venue).</summary>
public sealed record EventContent(Guid EventId, string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? VenueName, string TimeZoneId, string OrganizerName);

/// <summary>An order as the confirmation shows it: <see cref="Reference"/> is the short public reference.</summary>
public sealed record OrderContent(Guid OrderId, string Reference, EventContent Event, IReadOnlyList<TicketLine> Tickets);

/// <summary>Current business data to render a message at send time (rebuilt every time, never stored).</summary>
public interface INotificationContentReader
{
    Task<OrderContent?> GetOrderAsync(Guid orderId, CancellationToken cancellationToken);

    Task<EventContent?> GetEventAsync(Guid eventId, CancellationToken cancellationToken);

    /// <summary>The envelope of the outbox row that caused a message (tenant scoped), or <see langword="null"/> when purged.</summary>
    Task<MessageEnvelope?> GetSourceEventAsync(Guid eventMessageId, CancellationToken cancellationToken);

    /// <summary>The name of a ticket type, or <see langword="null"/> when it was deleted.</summary>
    Task<string?> GetTicketTypeNameAsync(Guid ticketTypeId, CancellationToken cancellationToken);
}

/// <summary>A ticket type's live availability: capacity minus sold and held, the figure the API shows.</summary>
public sealed record TicketTypeAvailability(Guid TicketTypeId, string Name, int Available);

public interface ITicketAvailabilityReader
{
    /// <summary>Live availability of every ticket type of the event, read through the repositories the API uses.</summary>
    Task<IReadOnlyList<TicketTypeAvailability>> GetForEventAsync(Guid eventId, CancellationToken cancellationToken);
}

/// <summary>Reads a template file for the lookup chain of research R125 (<c>organizers/&lt;tenantId&gt;/&lt;language&gt;/…</c>, <c>&lt;language&gt;/…</c>). Null when absent.</summary>
public interface ITemplateSource
{
    /// <param name="relativePath">Forward-slash path under <c>Notifications:TemplatesPath</c>; never contains <c>..</c>.</param>
    string? Read(string relativePath);
}
