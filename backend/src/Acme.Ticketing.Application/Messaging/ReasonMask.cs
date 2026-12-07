using System.Text.RegularExpressions;
using Acme.Ticketing.Application.Notifications;

namespace Acme.Ticketing.Application.Messaging;

/// <summary>
/// Makes free text safe to store as a dead-event reason (research R119, FR-1221): email addresses go through <see cref="ContactMask.Email"/>,
/// phone-like digit runs through <see cref="ContactMask.Phone"/>, and the result is cut to <see cref="MaxLength"/> characters.
/// </summary>
public static partial class ReasonMask
{
    public const int MaxLength = 200;

    public static string Sanitize(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return "unknown";
        }

        var masked = EmailPattern().Replace(reason, m => ContactMask.Email(m.Value) ?? "***");
        masked = PhonePattern().Replace(masked, m => ContactMask.Phone(m.Value) ?? "***");
        masked = masked.ReplaceLineEndings(" ").Trim();
        return masked.Length <= MaxLength ? masked : masked[..MaxLength];
    }

    [GeneratedRegex(@"[^\s@<>""']+@[^\s@<>""']+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\+?\d[\d\s\-().]{5,}\d", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex PhonePattern();
}
