using System.Text.RegularExpressions;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.Domain.Notifications;

/// <summary>
/// The channel identifier and contact address rules shared by the notification settings and alert preferences, and the
/// masking of contact values in audit entries (SEC-05). The Application layer checks that a channel has a registered sender.
/// </summary>
public static partial class ChannelRules
{
    public const string Email = "email";

    public const string Sms = "sms";

    public const int ChannelMaxLength = 20;

    public const int EmailMaxLength = Order.BuyerEmailMaxLength;

    public const int PhoneMaxLength = 16;

    /// <summary>The longest mask; a longer one becomes <c>***</c>. Equal to the Application's <c>ContactMask.MaxLength</c> (a unit test keeps them so).</summary>
    internal const int MaskMaxLength = 60;

    /// <summary>A channel id: lower-case letters, digits and hyphens, starting with a letter, at most 20 characters.</summary>
    public static bool IsChannelId(string? channel) => channel is not null && ChannelPattern().IsMatch(channel);

    /// <summary>True for <c>+</c> followed by 8 to 15 digits (E.164).</summary>
    public static bool IsE164(string? phone) => phone is not null && PhonePattern().IsMatch(phone);

    public static bool HasControlCharacters(string value) => value.Any(char.IsControl);

    /// <summary><c>j***@o***.example</c> for <c>jo@organizer.example</c>; never the full value; <see langword="null"/> stays none.</summary>
    internal static string? MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var at = email.LastIndexOf('@');
        if (at < 1 || at == email.Length - 1)
        {
            return "***";
        }

        var domain = email[(at + 1)..];
        var dot = domain.LastIndexOf('.');
        var host = dot > 0 ? domain[..dot] : domain;
        var tld = dot > 0 ? domain[(dot + 1)..] : string.Empty;
        var mask = $"{email[0]}***@{host[0]}***{(tld.Length > 0 ? "." + tld : string.Empty)}";
        return mask.Length <= MaskMaxLength ? mask : "***";
    }

    /// <summary><c>+84 *** ** 67</c> for <c>+84901234567</c>; never the full value; <see langword="null"/> stays none.</summary>
    internal static string? MaskPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var digits = phone.Where(char.IsAsciiDigit).ToArray();
        return digits.Length < 6
            ? "***"
            : $"+{digits[0]}{digits[1]} *** ** {digits[^2]}{digits[^1]}";
    }

    [GeneratedRegex("^[a-z][a-z0-9-]{0,19}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelPattern();

    [GeneratedRegex(@"^\+[0-9]{8,15}$", RegexOptions.CultureInvariant)]
    private static partial Regex PhonePattern();
}
