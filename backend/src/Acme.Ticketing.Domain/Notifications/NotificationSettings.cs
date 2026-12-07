using System.Text.RegularExpressions;
using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Domain.Notifications;

/// <summary>
/// The notification settings of one organizer (data-model.md <c>notification_settings</c>): whether notifications are on,
/// the language, the sender identity and which channels attendee confirmations use. No row means the defaults below.
/// Every create and change is audited as <c>notification-settings.updated</c> with the reply-to address masked
/// (SEC-05, SEC-07). Tenant, audit and version fields are written by persistence only. Hard deleted.
/// </summary>
public sealed partial class NotificationSettings : Entity, ITenantOwned, IRecordsAuditEvents
{
    public const string ItemType = "notification-settings";

    public const string UpdatedAction = "notification-settings.updated";

    public const bool DefaultEnabled = false;

    public const string DefaultLanguage = "en";

    public const bool DefaultAttendeeEmail = true;

    public const bool DefaultAttendeeSms = false;

    public const int LanguageMaxLength = 10;

    public const int SenderNameMaxLength = 100;

    public const int ReplyToMaxLength = ChannelRules.EmailMaxLength;

    public const int SmsSenderIdMaxLength = 11;

    private readonly List<PendingAuditEntry> _pendingAuditEntries = [];

    private NotificationSettings()
    {
    }

    public Guid TenantId { get; private set; }

    public bool Enabled { get; private set; }

    public string Language { get; private set; } = DefaultLanguage;

    public string? SenderName { get; private set; }

    public string? ReplyTo { get; private set; }

    public string? SmsSenderId { get; private set; }

    public bool AttendeeEmail { get; private set; } = DefaultAttendeeEmail;

    public bool AttendeeSms { get; private set; } = DefaultAttendeeSms;

    string IRecordsAuditEvents.AuditItemType => ItemType;

    IReadOnlyList<PendingAuditEntry> IRecordsAuditEvents.PendingAuditEntries => _pendingAuditEntries.AsReadOnly();

    void IRecordsAuditEvents.ClearPendingAuditEntries() => _pendingAuditEntries.Clear();

    /// <summary>
    /// Creates the settings. Rules: the language is a lower-case tag (<c>en</c>, <c>pt-BR</c>; the Application layer checks it
    /// is a shipped one); the sender name is at most 100 characters without control characters; the reply-to is a valid
    /// email of at most 254 characters; the SMS sender id is 3 to 11 letters or digits starting with a letter. Blank
    /// optional values are stored as none. Queues <c>notification-settings.updated</c> with the fields that differ from the defaults.
    /// </summary>
    public static NotificationSettings Create(
        bool enabled,
        string language,
        string? senderName,
        string? replyTo,
        string? smsSenderId,
        bool attendeeEmail,
        bool attendeeSms)
    {
        var values = Validate(enabled, language, senderName, replyTo, smsSenderId, attendeeEmail, attendeeSms);
        var settings = new NotificationSettings();
        var changes = Diff(new Values(DefaultEnabled, DefaultLanguage, null, null, null, DefaultAttendeeEmail, DefaultAttendeeSms), values);
        settings.Apply(values);
        settings._pendingAuditEntries.Add(new PendingAuditEntry(UpdatedAction, changes, BySystem: false));
        return settings;
    }

    /// <summary>Replaces every field with the same rules as <see cref="Create"/>; records the changed ones, or nothing when none changed.</summary>
    public void Update(
        bool enabled,
        string language,
        string? senderName,
        string? replyTo,
        string? smsSenderId,
        bool attendeeEmail,
        bool attendeeSms)
    {
        var values = Validate(enabled, language, senderName, replyTo, smsSenderId, attendeeEmail, attendeeSms);
        var changes = Diff(new Values(Enabled, Language, SenderName, ReplyTo, SmsSenderId, AttendeeEmail, AttendeeSms), values);
        Apply(values);
        if (changes.Count > 0)
        {
            _pendingAuditEntries.Add(new PendingAuditEntry(UpdatedAction, changes, BySystem: false));
        }
    }

    private static Values Validate(
        bool enabled,
        string language,
        string? senderName,
        string? replyTo,
        string? smsSenderId,
        bool attendeeEmail,
        bool attendeeSms)
    {
        var lang = language?.Trim();
        if (string.IsNullOrEmpty(lang) || lang.Length > LanguageMaxLength || !LanguagePattern().IsMatch(lang))
        {
            throw new DomainValidationException(Fields.Language, "Language must be a language tag such as en or pt-BR.");
        }

        var sender = Blank(senderName);
        if (sender is not null && (sender.Length > SenderNameMaxLength || ChannelRules.HasControlCharacters(sender)))
        {
            throw new DomainValidationException(
                Fields.SenderName,
                $"Sender name must be at most {SenderNameMaxLength} characters without control characters.");
        }

        var reply = Blank(replyTo);
        if (reply is not null && !Order.IsValidEmail(reply))
        {
            throw new DomainValidationException(Fields.ReplyTo, "Reply-to must be a valid email address of at most 254 characters.");
        }

        var sms = Blank(smsSenderId);
        if (sms is not null && !SmsSenderPattern().IsMatch(sms))
        {
            throw new DomainValidationException(Fields.SmsSenderId, "SMS sender id must be 3 to 11 letters or digits and start with a letter.");
        }

        return new Values(enabled, lang, sender, reply, sms, attendeeEmail, attendeeSms);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static List<AuditChange> Diff(Values old, Values now)
    {
        List<AuditChange> changes = [];
        Add(changes, Fields.Enabled, Text(old.Enabled), Text(now.Enabled));
        Add(changes, Fields.Language, old.Language, now.Language);
        Add(changes, Fields.SenderName, old.SenderName, now.SenderName);
        Add(changes, Fields.ReplyTo, ChannelRules.MaskEmail(old.ReplyTo), ChannelRules.MaskEmail(now.ReplyTo), different: old.ReplyTo != now.ReplyTo);
        Add(changes, Fields.SmsSenderId, old.SmsSenderId, now.SmsSenderId);
        Add(changes, Fields.AttendeeEmail, Text(old.AttendeeEmail), Text(now.AttendeeEmail));
        Add(changes, Fields.AttendeeSms, Text(old.AttendeeSms), Text(now.AttendeeSms));
        return changes;
    }

    private static void Add(List<AuditChange> changes, string field, string? oldValue, string? newValue, bool? different = null)
    {
        if (different ?? !string.Equals(oldValue, newValue, StringComparison.Ordinal))
        {
            changes.Add(new AuditChange(field, oldValue, newValue));
        }
    }

    private static string Text(bool value) => value ? "true" : "false";

    private void Apply(Values values)
    {
        Enabled = values.Enabled;
        Language = values.Language;
        SenderName = values.SenderName;
        ReplyTo = values.ReplyTo;
        SmsSenderId = values.SmsSenderId;
        AttendeeEmail = values.AttendeeEmail;
        AttendeeSms = values.AttendeeSms;
    }

    [GeneratedRegex("^[a-z]{2,3}(-[A-Za-z0-9]{2,5})?$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{2,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex SmsSenderPattern();

    private sealed record Values(
        bool Enabled,
        string Language,
        string? SenderName,
        string? ReplyTo,
        string? SmsSenderId,
        bool AttendeeEmail,
        bool AttendeeSms);

    /// <summary>camelCase field names, matching the API's error keys and audit change fields.</summary>
    public static class Fields
    {
        public const string Enabled = "enabled";
        public const string Language = "language";
        public const string SenderName = "senderName";
        public const string ReplyTo = "replyTo";
        public const string SmsSenderId = "smsSenderId";
        public const string AttendeeEmail = "attendeeEmail";
        public const string AttendeeSms = "attendeeSms";
    }
}
