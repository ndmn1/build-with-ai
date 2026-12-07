using System.Globalization;
using Acme.Ticketing.Application.Orders;
using Microsoft.Extensions.Configuration;

namespace Acme.Ticketing.Application;

/// <summary>One whole-number setting: its key below the section, its inclusive range and how to read the bound value.</summary>
internal sealed record IntRule<TOptions>(string Key, int Min, int Max, Func<TOptions, int> Get);

/// <summary>
/// Shared checks of the feature 012 option validators (CB-04). Messages name the full key and never repeat a value, so a
/// secret that sits next to a bad setting cannot leak through a failure message (FR-1236).
/// </summary>
internal static class OptionRules
{
    /// <summary>
    /// Flags every rule whose raw configuration value is present and not a whole number (the binder would turn an empty value
    /// silently into the default), then range-checks the bound value of every other rule.
    /// </summary>
    public static void CheckIntegers<TOptions>(List<string> failures, string section, TOptions options, IConfiguration? configuration, IReadOnlyList<IntRule<TOptions>> rules)
    {
        foreach (var rule in rules)
        {
            var raw = configuration?[$"{section}:{rule.Key}"];
            if (raw is not null && !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                failures.Add($"{section}:{rule.Key} must be a whole number.");
                continue;
            }

            OptionRange.Check(failures, section, rule.Key, rule.Get(options), rule.Min, rule.Max);
        }
    }

    public static bool Is(string? value, string expected) => string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

    public static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);
}
