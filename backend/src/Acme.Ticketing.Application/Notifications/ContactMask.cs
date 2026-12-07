namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// Masks contact details and ticket codes for display, logs, audit, dead-event reasons and the API (research R128, FR-1221):
/// <c>j***@o***.example</c> and <c>+84 *** ** 67</c>. Never the full value, never throws, at most <see cref="MaxLength"/>
/// characters, <see langword="null"/> when there is nothing to mask. The email and phone formats are identical to the Domain's
/// audit masks (<c>ChannelRules</c>); a unit test keeps them so.
/// </summary>
public static class ContactMask
{
    public const int MaxLength = 60;

    private const string Hidden = "***";

    public static string? Email(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var at = email.LastIndexOf('@');
        if (at < 1 || at == email.Length - 1)
        {
            return Hidden;
        }

        var domain = email[(at + 1)..];
        var dot = domain.LastIndexOf('.');
        var host = dot > 0 ? domain[..dot] : domain;
        var tld = dot > 0 ? domain[(dot + 1)..] : string.Empty;
        return Cap($"{email[0]}***@{host[0]}***{(tld.Length > 0 ? "." + tld : string.Empty)}");
    }

    public static string? Phone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var digits = phone.Where(char.IsAsciiDigit).ToArray();
        return digits.Length < 6 ? Hidden : $"+{digits[0]}{digits[1]} *** ** {digits[^2]}{digits[^1]}";
    }

    /// <summary>Only the last two characters of a long code; nothing of a short one.</summary>
    public static string? TicketCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var trimmed = code.Trim();
        return trimmed.Length >= 8 ? Cap($"{Hidden}{trimmed[^2..]}") : Hidden;
    }

    /// <summary>The mask for an address of the given channel id; <c>***</c> for a channel with no known format.</summary>
    public static string? For(string channel, string? address) => channel switch
    {
        "email" => Email(address),
        "sms" => Phone(address),
        _ => string.IsNullOrWhiteSpace(address) ? null : Hidden,
    };

    private static string Cap(string mask) => mask.Length <= MaxLength ? mask : Hidden;
}
