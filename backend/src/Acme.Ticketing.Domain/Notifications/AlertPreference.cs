using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Domain.Notifications;

/// <summary>
/// What one organizer user wants to be alerted about and where (data-model.md <c>alert_preferences</c> and
/// <c>alert_subscriptions</c>): the user's email and phone and a list of subscriptions. One per user and organizer.
/// <see cref="Replace"/> is a full replacement. Audited as <c>alert-preference.updated</c> and <c>alert-preference.deleted</c>
/// with email and phone masked (SEC-05, SEC-07). Tenant, audit and version fields are written by persistence only.
/// </summary>
public sealed class AlertPreference : Entity, ITenantOwned, IRecordsAuditEvents
{
    public const string ItemType = "alert-preference";

    public const string UpdatedAction = "alert-preference.updated";

    public const string DeletedAction = "alert-preference.deleted";

    public const int UserIdMaxLength = 100;

    public const int MaxSubscriptions = 24;

    private readonly List<AlertSubscription> _subscriptions = [];
    private readonly List<PendingAuditEntry> _pendingAuditEntries = [];

    private AlertPreference()
    {
    }

    public Guid TenantId { get; private set; }

    public string UserId { get; private set; } = string.Empty;

    public string? Email { get; private set; }

    /// <summary>E.164 (<c>+</c> and 8 to 15 digits).</summary>
    public string? Phone { get; private set; }

    public IReadOnlyCollection<AlertSubscription> Subscriptions => _subscriptions.AsReadOnly();

    string IRecordsAuditEvents.AuditItemType => ItemType;

    IReadOnlyList<PendingAuditEntry> IRecordsAuditEvents.PendingAuditEntries => _pendingAuditEntries.AsReadOnly();

    void IRecordsAuditEvents.ClearPendingAuditEntries() => _pendingAuditEntries.Clear();

    /// <summary>
    /// Creates the preference. The user id is required, at most 100 characters, with no control characters. See
    /// <see cref="Replace"/> for the other rules. Queues <c>alert-preference.updated</c> with the values set.
    /// </summary>
    public static AlertPreference Create(string userId, string? email, string? phone, IReadOnlyList<AlertSubscriptionRequest> subscriptions)
    {
        var id = userId?.Trim();
        if (string.IsNullOrEmpty(id) || id.Length > UserIdMaxLength || ChannelRules.HasControlCharacters(id))
        {
            throw new DomainValidationException(
                Fields.UserId,
                $"User id is required, at most {UserIdMaxLength} characters, without control characters.");
        }

        var (mail, tel, subs) = Validate(email, phone, subscriptions);
        var preference = new AlertPreference { UserId = id };
        var changes = Diff(null, null, null, mail, tel, subs);
        preference.Apply(mail, tel, subs);
        preference._pendingAuditEntries.Add(new PendingAuditEntry(UpdatedAction, changes, BySystem: false));
        return preference;
    }

    /// <summary>
    /// Replaces the email, phone and every subscription (an omitted address is cleared). Rules: the email is valid and at most
    /// 254 characters; the phone is E.164; at most 24 subscriptions; each kind is an <see cref="AlertKind"/>; each channel is a
    /// channel id whose address is present (<c>email</c> needs the email, <c>sms</c> the phone); change kinds only with
    /// <c>event-changed</c> and from <see cref="EventChangeKind"/>; no duplicate kind and channel. Nothing changes if a rule is
    /// broken. Records the changed fields, or nothing when none changed.
    /// </summary>
    public void Replace(string? email, string? phone, IReadOnlyList<AlertSubscriptionRequest> subscriptions)
    {
        var (mail, tel, subs) = Validate(email, phone, subscriptions);
        var changes = Diff(Email, Phone, Summary(_subscriptions), mail, tel, subs);
        Apply(mail, tel, subs);
        if (changes.Count > 0)
        {
            _pendingAuditEntries.Add(new PendingAuditEntry(UpdatedAction, changes, BySystem: false));
        }
    }

    /// <summary>Queues <c>alert-preference.deleted</c> with the masked old values; persistence deletes the row and its subscriptions.</summary>
    public void Delete() =>
        _pendingAuditEntries.Add(new PendingAuditEntry(DeletedAction, Diff(Email, Phone, Summary(_subscriptions), null, null, []), BySystem: false));

    private static (string? Email, string? Phone, List<AlertSubscription> Subscriptions) Validate(
        string? email,
        string? phone,
        IReadOnlyList<AlertSubscriptionRequest> subscriptions)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        var mail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        if (mail is not null && !Order.IsValidEmail(mail))
        {
            throw new DomainValidationException(Fields.Email, "Email must be a valid email address of at most 254 characters.");
        }

        var tel = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        if (tel is not null && !ChannelRules.IsE164(tel))
        {
            throw new DomainValidationException(Fields.Phone, "Phone must be in E.164 form: + and 8 to 15 digits.");
        }

        if (subscriptions.Count > MaxSubscriptions)
        {
            throw new DomainValidationException(Fields.Subscriptions, $"At most {MaxSubscriptions} subscriptions are allowed.");
        }

        var result = new List<AlertSubscription>(subscriptions.Count);
        var seen = new HashSet<(string, string)>();
        for (var i = 0; i < subscriptions.Count; i++)
        {
            var request = subscriptions[i];
            if (!AlertKind.IsValid(request.Kind))
            {
                throw new DomainValidationException(Fields.SubscriptionKind(i), $"Kind must be one of {string.Join(", ", AlertKind.All)}.");
            }

            if (!ChannelRules.IsChannelId(request.Channel))
            {
                throw new DomainValidationException(Fields.SubscriptionChannel(i), "Channel must be a channel identifier such as email or sms.");
            }

            if ((request.Channel == ChannelRules.Email && mail is null) || (request.Channel == ChannelRules.Sms && tel is null))
            {
                var needed = request.Channel == ChannelRules.Email ? "an email address" : "a phone number";
                throw new DomainValidationException(Fields.SubscriptionChannel(i), $"A subscription on {request.Channel} needs {needed}.");
            }

            var kinds = request.ChangeKinds ?? [];
            if (kinds.Count > 0 && (request.Kind != AlertKind.EventChanged || kinds.Any(k => !EventChangeKind.IsValid(k))))
            {
                throw new DomainValidationException(
                    Fields.SubscriptionChangeKinds(i),
                    $"Change kinds are only for {AlertKind.EventChanged} and must be among {string.Join(", ", EventChangeKind.All)}.");
            }

            if (!seen.Add((request.Kind, request.Channel)))
            {
                throw new DomainValidationException(Fields.Subscription(i), "Each kind and channel may appear only once.");
            }

            result.Add(AlertSubscription.Create(request.Kind, request.Channel, kinds));
        }

        return (mail, tel, result);
    }

    private static string Summary(IEnumerable<AlertSubscription> subscriptions) => string.Join(',', subscriptions.Select(s => s.Summary));

    private static List<AuditChange> Diff(string? oldEmail, string? oldPhone, string? oldSubscriptions, string? email, string? phone, List<AlertSubscription> subscriptions)
    {
        List<AuditChange> changes = [];
        if (!string.Equals(oldEmail, email, StringComparison.Ordinal))
        {
            changes.Add(new AuditChange(Fields.Email, ChannelRules.MaskEmail(oldEmail), ChannelRules.MaskEmail(email)));
        }

        if (!string.Equals(oldPhone, phone, StringComparison.Ordinal))
        {
            changes.Add(new AuditChange(Fields.Phone, ChannelRules.MaskPhone(oldPhone), ChannelRules.MaskPhone(phone)));
        }

        var now = subscriptions.Count == 0 ? null : Summary(subscriptions);
        var before = string.IsNullOrEmpty(oldSubscriptions) ? null : oldSubscriptions;
        if (!string.Equals(before, now, StringComparison.Ordinal))
        {
            changes.Add(new AuditChange(Fields.Subscriptions, before, now));
        }

        return changes;
    }

    private void Apply(string? email, string? phone, List<AlertSubscription> subscriptions)
    {
        Email = email;
        Phone = phone;
        _subscriptions.Clear();
        _subscriptions.AddRange(subscriptions);
    }

    /// <summary>camelCase field names, matching the API's error keys and audit change fields.</summary>
    public static class Fields
    {
        public const string UserId = "userId";
        public const string Email = "email";
        public const string Phone = "phone";
        public const string Subscriptions = "subscriptions";

        public static string Subscription(int index) => $"subscriptions[{index}]";

        public static string SubscriptionKind(int index) => $"subscriptions[{index}].kind";

        public static string SubscriptionChannel(int index) => $"subscriptions[{index}].channel";

        public static string SubscriptionChangeKinds(int index) => $"subscriptions[{index}].changeKinds";
    }
}
