using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Messaging;

/// <summary>
/// Settings section <c>Messaging</c> (feature 012 contracts/settings.md, INT-02, CB-04). Off by default; while off, nothing but
/// <see cref="Enabled"/> is read or required. <see cref="RabbitMqOptions.ConnectionString"/> is a secret: it is never logged and
/// never part of a validation message.
/// </summary>
public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    public const string RabbitMqProvider = "RabbitMq";

    public const string MemoryProvider = "Memory";

    public bool Enabled { get; set; }

    public string Provider { get; set; } = RabbitMqProvider;

    /// <summary>False: this copy runs only the API (no relay, no consumers, no dispatcher).</summary>
    public bool WorkersEnabled { get; set; } = true;

    public RabbitMqOptions RabbitMq { get; set; } = new();

    public OutboxOptions Outbox { get; set; } = new();

    public ConsumerOptions Consumers { get; set; } = new();

    public bool IsRabbitMq => OptionRules.Is(Provider, RabbitMqProvider);
}

public sealed class RabbitMqOptions
{
    /// <summary>Secret: <c>amqp://user:pass@host:5672/vhost</c>. Required for the <c>RabbitMq</c> provider.</summary>
    public string? ConnectionString { get; set; }

    public int Prefetch { get; set; } = 16;

    public int PublishTimeoutMilliseconds { get; set; } = 5000;

    public TimeSpan PublishTimeout => TimeSpan.FromMilliseconds(PublishTimeoutMilliseconds);
}

public sealed class OutboxOptions
{
    public int PollIntervalMilliseconds { get; set; } = 500;

    public int BatchSize { get; set; } = 100;

    public int ClaimSeconds { get; set; } = 60;

    public int BreakerFailures { get; set; } = 5;

    public int BreakerOpenSeconds { get; set; } = 15;

    public int LagWarnSeconds { get; set; } = 60;

    public int RetentionDays { get; set; } = 7;
}

public sealed class ConsumerOptions
{
    public int MaxAttempts { get; set; } = 5;

    public int RetryBaseSeconds { get; set; } = 10;

    public int RetryMaxSeconds { get; set; } = 600;

    public int ConsumedRetentionDays { get; set; } = 14;

    public int DeadRetentionDays { get; set; } = 90;

    /// <summary>The delay before attempt <c>attempt + 1</c>: <c>RetryBaseSeconds × 2^(attempt − 1)</c>, capped (contracts/events.md rule 3).</summary>
    public TimeSpan RetryDelay(int attempt)
    {
        var exponent = Math.Clamp(attempt - 1, 0, 30);
        var seconds = Math.Min((double)RetryBaseSeconds * (1L << exponent), RetryMaxSeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}

/// <summary>
/// Validates the <c>Messaging</c> section when it is on and checks nothing while it is off. The rules that span sections
/// (<see cref="CrossSectionRules"/>) are checked separately.
/// </summary>
public sealed class MessagingOptionsValidator(IConfiguration? configuration = null) : IValidateOptions<MessagingOptions>
{
    private const string Section = MessagingOptions.SectionName;

    private static readonly IReadOnlyList<IntRule<MessagingOptions>> Rules =
    [
        new("RabbitMq:Prefetch", 1, 500, o => o.RabbitMq.Prefetch),
        new("RabbitMq:PublishTimeoutMilliseconds", 100, 60_000, o => o.RabbitMq.PublishTimeoutMilliseconds),
        new("Outbox:PollIntervalMilliseconds", 100, 60_000, o => o.Outbox.PollIntervalMilliseconds),
        new("Outbox:BatchSize", 1, 1000, o => o.Outbox.BatchSize),
        new("Outbox:ClaimSeconds", 10, 600, o => o.Outbox.ClaimSeconds),
        new("Outbox:BreakerFailures", 1, 100, o => o.Outbox.BreakerFailures),
        new("Outbox:BreakerOpenSeconds", 1, 600, o => o.Outbox.BreakerOpenSeconds),
        new("Outbox:LagWarnSeconds", 5, 86_400, o => o.Outbox.LagWarnSeconds),
        new("Outbox:RetentionDays", 1, 365, o => o.Outbox.RetentionDays),
        new("Consumers:MaxAttempts", 1, 20, o => o.Consumers.MaxAttempts),
        new("Consumers:RetryBaseSeconds", 1, 3600, o => o.Consumers.RetryBaseSeconds),
        new("Consumers:ConsumedRetentionDays", 1, 365, o => o.Consumers.ConsumedRetentionDays),
        new("Consumers:DeadRetentionDays", 1, 3650, o => o.Consumers.DeadRetentionDays),
    ];

    public ValidateOptionsResult Validate(string? name, MessagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (!options.IsRabbitMq && !OptionRules.Is(options.Provider, MessagingOptions.MemoryProvider))
        {
            failures.Add($"{Section}:{nameof(MessagingOptions.Provider)} must be {MessagingOptions.RabbitMqProvider} or {MessagingOptions.MemoryProvider}.");
        }

        if (options.IsRabbitMq && OptionRules.IsBlank(options.RabbitMq.ConnectionString))
        {
            failures.Add($"{Section}:RabbitMq:{nameof(RabbitMqOptions.ConnectionString)} is required when {Section}:{nameof(MessagingOptions.Provider)} is {MessagingOptions.RabbitMqProvider}.");
        }

        OptionRules.CheckIntegers(failures, Section, options, configuration, Rules);
        CheckRetryMax(failures, options, configuration);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void CheckRetryMax(List<string> failures, MessagingOptions options, IConfiguration? configuration)
    {
        var key = "Consumers:RetryMaxSeconds";
        var raw = configuration?[$"{Section}:{key}"];
        if (raw is not null && !int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            failures.Add($"{Section}:{key} must be a whole number.");
            return;
        }

        var max = options.Consumers.RetryMaxSeconds;
        if (max < options.Consumers.RetryBaseSeconds)
        {
            failures.Add($"{Section}:{key} must be at least {Section}:Consumers:RetryBaseSeconds ({options.Consumers.RetryBaseSeconds}).");
        }
        else
        {
            OptionRange.Check(failures, Section, key, max, 1, 86_400);
        }
    }
}

/// <summary>
/// The rules that span sections (contracts/settings.md "Cross-section rules", FR-1230), in one place: the messages name both keys.
/// </summary>
public static class CrossSectionRules
{
    public static IReadOnlyList<string> Check(MessagingOptions messaging, NotificationOptions notifications, Live.LiveOptions live)
    {
        ArgumentNullException.ThrowIfNull(messaging);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(live);
        var failures = new List<string>();
        if (!messaging.Enabled)
        {
            if (notifications.Enabled)
            {
                failures.Add("Notifications:Enabled requires Messaging:Enabled to be true.");
            }

            if (live.Enabled)
            {
                failures.Add("Live:Enabled requires Messaging:Enabled to be true.");
            }

            return failures;
        }

        var publishTimeoutSeconds = messaging.RabbitMq.PublishTimeoutMilliseconds / 1000.0;
        if (messaging.Outbox.ClaimSeconds <= publishTimeoutSeconds)
        {
            failures.Add("Messaging:Outbox:ClaimSeconds must be greater than Messaging:RabbitMq:PublishTimeoutMilliseconds (in seconds).");
        }

        if (messaging.Consumers.ConsumedRetentionDays < messaging.Outbox.RetentionDays)
        {
            failures.Add("Messaging:Consumers:ConsumedRetentionDays must be at least Messaging:Outbox:RetentionDays.");
        }

        return failures;
    }
}

/// <summary>
/// Runs <see cref="CrossSectionRules"/> at startup, attached to the <c>Messaging</c> options so it runs whether or not messaging is
/// on (rule 1 is about messaging being off).
/// </summary>
public sealed class CrossSectionOptionsValidator(IOptions<NotificationOptions> notifications, IOptions<Live.LiveOptions> live) : IValidateOptions<MessagingOptions>
{
    public ValidateOptionsResult Validate(string? name, MessagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = CrossSectionRules.Check(options, notifications.Value, live.Value);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
