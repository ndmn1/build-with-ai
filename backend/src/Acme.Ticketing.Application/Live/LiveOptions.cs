using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Live;

/// <summary>
/// Settings section <c>Live</c> (feature 012 contracts/settings.md, INT-07, CB-04). Off by default; while off, nothing but
/// <see cref="Enabled"/> is read or required. The backplane connection string is a secret and never part of a message.
/// </summary>
public sealed class LiveOptions
{
    public const string SectionName = "Live";

    public const string RedisBackplane = "Redis";

    public const string NoBackplane = "None";

    public bool Enabled { get; set; }

    public BackplaneOptions Backplane { get; set; } = new();

    public bool AllowQueryStringToken { get; set; }

    public int MaxConnectionsPerUser { get; set; } = 5;

    public int MaxConnectionsPerOrganizer { get; set; } = 200;

    public int MaxUpdateBytes { get; set; } = 4096;

    public int MaxUpdatesPerSecondPerSubscriber { get; set; } = 4;

    public int SendTimeoutMilliseconds { get; set; } = 2000;

    public int KeepAliveSeconds { get; set; } = 15;

    public int ClientTimeoutSeconds { get; set; } = 45;

    public int BufferBytes { get; set; } = 65_536;
}

public sealed class BackplaneOptions
{
    public string Provider { get; set; } = LiveOptions.NoBackplane;

    /// <summary>Secret; required for the <c>Redis</c> backplane. Shares no key or setting with <c>Cache:*</c>.</summary>
    public string? ConnectionString { get; set; }

    public bool IsRedis => OptionRules.Is(Provider, LiveOptions.RedisBackplane);
}

/// <summary>Validates the <c>Live</c> section when it is on and checks nothing while it is off.</summary>
public sealed class LiveOptionsValidator(IConfiguration? configuration = null) : IValidateOptions<LiveOptions>
{
    private const string Section = LiveOptions.SectionName;

    private static readonly IReadOnlyList<IntRule<LiveOptions>> Rules =
    [
        new("MaxConnectionsPerUser", 1, 100, o => o.MaxConnectionsPerUser),
        new("MaxConnectionsPerOrganizer", 1, 10_000, o => o.MaxConnectionsPerOrganizer),
        new("MaxUpdateBytes", 256, 65_536, o => o.MaxUpdateBytes),
        new("MaxUpdatesPerSecondPerSubscriber", 1, 50, o => o.MaxUpdatesPerSecondPerSubscriber),
        new("SendTimeoutMilliseconds", 100, 60_000, o => o.SendTimeoutMilliseconds),
        new("KeepAliveSeconds", 1, 120, o => o.KeepAliveSeconds),
        new("ClientTimeoutSeconds", 1, 600, o => o.ClientTimeoutSeconds),
        new("BufferBytes", 4096, 1_048_576, o => o.BufferBytes),
    ];

    public ValidateOptionsResult Validate(string? name, LiveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        OptionRules.CheckIntegers(failures, Section, options, configuration, Rules);
        if (options.MaxConnectionsPerOrganizer < options.MaxConnectionsPerUser)
        {
            failures.Add($"{Section}:{nameof(LiveOptions.MaxConnectionsPerOrganizer)} must be at least {Section}:{nameof(LiveOptions.MaxConnectionsPerUser)}.");
        }

        if (options.ClientTimeoutSeconds < 2 * options.KeepAliveSeconds)
        {
            failures.Add($"{Section}:{nameof(LiveOptions.ClientTimeoutSeconds)} must be at least twice {Section}:{nameof(LiveOptions.KeepAliveSeconds)}.");
        }

        if (!options.Backplane.IsRedis && !OptionRules.Is(options.Backplane.Provider, LiveOptions.NoBackplane))
        {
            failures.Add($"{Section}:Backplane:{nameof(BackplaneOptions.Provider)} must be {LiveOptions.RedisBackplane} or {LiveOptions.NoBackplane}.");
        }

        if (options.Backplane.IsRedis && OptionRules.IsBlank(options.Backplane.ConnectionString))
        {
            failures.Add($"{Section}:Backplane:{nameof(BackplaneOptions.ConnectionString)} is required for the {LiveOptions.RedisBackplane} backplane.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
