using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// Settings section <c>Notifications</c> (feature 012 contracts/settings.md, INT-06, CB-04). Off by default; while off, nothing but
/// <see cref="Enabled"/> is read or required. <see cref="SmtpOptions.Password"/> is a secret and is never part of a message.
/// </summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    public const string SmtpProvider = "Smtp";

    public const string SnsProvider = "Sns";

    public const string RecordingProvider = "Recording";

    /// <summary>The languages the service ships templates for.</summary>
    public static IReadOnlyList<string> ShippedLanguages { get; } = ["en"];

    public bool Enabled { get; set; }

    public string TemplatesPath { get; set; } = "templates";

    public string DefaultLanguage { get; set; } = "en";

    public int MaxAttempts { get; set; } = 6;

    public int RetryBaseSeconds { get; set; } = 30;

    public int RetryMaxSeconds { get; set; } = 3600;

    public int MessageTtlHours { get; set; } = 24;

    public int PollIntervalMilliseconds { get; set; } = 1000;

    public int DispatchBatchSize { get; set; } = 50;

    public int Concurrency { get; set; } = 8;

    public int ClaimSeconds { get; set; } = 120;

    public int SendTimeoutSeconds { get; set; } = 30;

    public int BreakerFailures { get; set; } = 5;

    public int BreakerOpenSeconds { get; set; } = 30;

    public int DailyCapPerOrganizer { get; set; } = 1000;

    public int MaxTicketsListed { get; set; } = 20;

    public int RecordRetentionDays { get; set; } = 30;

    public int TestMessagesPerMinute { get; set; } = 5;

    public EmailOptions Email { get; set; } = new();

    public SmsOptions Sms { get; set; } = new();
}

public sealed class EmailOptions
{
    public string Provider { get; set; } = NotificationOptions.SmtpProvider;

    /// <summary>The verified sender identity; required and valid when notifications are on.</summary>
    public string? FromAddress { get; set; }

    public SmtpOptions Smtp { get; set; } = new();
}

public sealed class SmtpOptions
{
    public const string NoSecurity = "None";

    public const string StartTls = "StartTls";

    public const string Tls = "Tls";

    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public string Security { get; set; } = StartTls;

    public string? Username { get; set; }

    /// <summary>Secret; required when <see cref="Username"/> is set.</summary>
    public string? Password { get; set; }
}

public sealed class SmsOptions
{
    public string Provider { get; set; } = NotificationOptions.RecordingProvider;

    public SnsOptions Sns { get; set; } = new();
}

public sealed class SnsOptions
{
    public string? Region { get; set; }

    /// <summary>Optional emulator URL for Development.</summary>
    public string? ServiceUrl { get; set; }
}

/// <summary>
/// Validates the <c>Notifications</c> section when it is on and checks nothing while it is off. <c>Security=None</c> is allowed
/// only where <paramref name="allowUnencryptedSmtp"/> is true (Development and Testing).
/// </summary>
public sealed class NotificationOptionsValidator(IConfiguration? configuration = null, bool allowUnencryptedSmtp = false) : IValidateOptions<NotificationOptions>
{
    private const string Section = NotificationOptions.SectionName;

    private static readonly IReadOnlyList<IntRule<NotificationOptions>> Rules =
    [
        new("MaxAttempts", 1, 20, o => o.MaxAttempts),
        new("RetryBaseSeconds", 1, 3600, o => o.RetryBaseSeconds),
        new("RetryMaxSeconds", 1, 86_400, o => o.RetryMaxSeconds),
        new("MessageTtlHours", 1, 168, o => o.MessageTtlHours),
        new("PollIntervalMilliseconds", 100, 60_000, o => o.PollIntervalMilliseconds),
        new("DispatchBatchSize", 1, 500, o => o.DispatchBatchSize),
        new("Concurrency", 1, 64, o => o.Concurrency),
        new("ClaimSeconds", 1, 900, o => o.ClaimSeconds),
        new("SendTimeoutSeconds", 1, 120, o => o.SendTimeoutSeconds),
        new("BreakerFailures", 1, 100, o => o.BreakerFailures),
        new("BreakerOpenSeconds", 1, 600, o => o.BreakerOpenSeconds),
        new("DailyCapPerOrganizer", 1, 1_000_000, o => o.DailyCapPerOrganizer),
        new("MaxTicketsListed", 1, 200, o => o.MaxTicketsListed),
        new("RecordRetentionDays", 1, 365, o => o.RecordRetentionDays),
        new("TestMessagesPerMinute", 1, 60, o => o.TestMessagesPerMinute),
        new("Email:Smtp:Port", 1, 65_535, o => o.Email.Smtp.Port),
    ];

    public ValidateOptionsResult Validate(string? name, NotificationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        OptionRules.CheckIntegers(failures, Section, options, configuration, Rules);
        CheckRelations(failures, options);
        if (!NotificationOptions.ShippedLanguages.Contains(options.DefaultLanguage, StringComparer.Ordinal))
        {
            failures.Add($"{Section}:{nameof(NotificationOptions.DefaultLanguage)} must be a shipped language ({string.Join(", ", NotificationOptions.ShippedLanguages)}).");
        }

        CheckEmail(failures, options);
        CheckSms(failures, options);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void CheckRelations(List<string> failures, NotificationOptions options)
    {
        if (options.RetryMaxSeconds < options.RetryBaseSeconds)
        {
            failures.Add($"{Section}:{nameof(NotificationOptions.RetryMaxSeconds)} must be at least {Section}:{nameof(NotificationOptions.RetryBaseSeconds)}.");
        }

        if (options.ClaimSeconds <= options.SendTimeoutSeconds)
        {
            failures.Add($"{Section}:{nameof(NotificationOptions.ClaimSeconds)} must be greater than {Section}:{nameof(NotificationOptions.SendTimeoutSeconds)}.");
        }
    }

    private void CheckEmail(List<string> failures, NotificationOptions options)
    {
        var email = options.Email;
        var smtp = email.Smtp;
        if (!OptionRules.Is(email.Provider, NotificationOptions.SmtpProvider) && !OptionRules.Is(email.Provider, NotificationOptions.RecordingProvider))
        {
            failures.Add($"{Section}:Email:{nameof(EmailOptions.Provider)} must be {NotificationOptions.SmtpProvider} or {NotificationOptions.RecordingProvider}.");
        }

        if (!IsAddress(email.FromAddress))
        {
            failures.Add($"{Section}:Email:{nameof(EmailOptions.FromAddress)} must be a valid email address.");
        }

        if (!OptionRules.Is(email.Provider, NotificationOptions.SmtpProvider))
        {
            return;
        }

        if (OptionRules.IsBlank(smtp.Host))
        {
            failures.Add($"{Section}:Email:Smtp:{nameof(SmtpOptions.Host)} is required for the {NotificationOptions.SmtpProvider} provider.");
        }

        if (!OptionRules.IsBlank(smtp.Username) && OptionRules.IsBlank(smtp.Password))
        {
            failures.Add($"{Section}:Email:Smtp:{nameof(SmtpOptions.Password)} is required when {Section}:Email:Smtp:{nameof(SmtpOptions.Username)} is set.");
        }

        if (OptionRules.Is(smtp.Security, SmtpOptions.NoSecurity))
        {
            if (!allowUnencryptedSmtp)
            {
                failures.Add($"{Section}:Email:Smtp:{nameof(SmtpOptions.Security)} must not be {SmtpOptions.NoSecurity} outside Development.");
            }
        }
        else if (!OptionRules.Is(smtp.Security, SmtpOptions.StartTls) && !OptionRules.Is(smtp.Security, SmtpOptions.Tls))
        {
            failures.Add($"{Section}:Email:Smtp:{nameof(SmtpOptions.Security)} must be {SmtpOptions.NoSecurity}, {SmtpOptions.StartTls} or {SmtpOptions.Tls}.");
        }
    }

    private static void CheckSms(List<string> failures, NotificationOptions options)
    {
        var sms = options.Sms;
        if (!OptionRules.Is(sms.Provider, NotificationOptions.SnsProvider) && !OptionRules.Is(sms.Provider, NotificationOptions.RecordingProvider))
        {
            failures.Add($"{Section}:Sms:{nameof(SmsOptions.Provider)} must be {NotificationOptions.SnsProvider} or {NotificationOptions.RecordingProvider}.");
        }
        else if (OptionRules.Is(sms.Provider, NotificationOptions.SnsProvider) && OptionRules.IsBlank(sms.Sns.Region))
        {
            failures.Add($"{Section}:Sms:Sns:{nameof(SnsOptions.Region)} is required for the {NotificationOptions.SnsProvider} provider.");
        }
    }

    private static bool IsAddress(string? value) =>
        !OptionRules.IsBlank(value)
        && value!.Length <= 254
        && MailAddress.TryCreate(value, out var address)
        && string.Equals(address.Address, value, StringComparison.Ordinal)
        && address.Host.Contains('.', StringComparison.Ordinal);
}
