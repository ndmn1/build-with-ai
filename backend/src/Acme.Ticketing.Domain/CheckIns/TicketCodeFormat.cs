namespace Acme.Ticketing.Domain.CheckIns;

/// <summary>
/// The one place a scanned or typed ticket code is normalized and masked (feature 006 research R86). A code is 26 characters of
/// Crockford Base32 (research R61). Surrounding spaces and lower case are ignored, and Crockford's aliases apply
/// (<c>O</c> is <c>0</c>, <c>I</c> and <c>L</c> are <c>1</c>). Anything else is not a code. A ticket code is a secret, so it is
/// never logged in full: <see cref="Mask"/> keeps its first 4 characters.
/// </summary>
public static class TicketCodeFormat
{
    /// <summary>Crockford Base32: the digits and the letters without <c>I</c>, <c>L</c>, <c>O</c> and <c>U</c>.</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public const int Length = 26;

    /// <summary>How many characters of a code a log line or response may show.</summary>
    public const int MaskedPrefixLength = 4;

    /// <summary>Anything longer than this (before trimming) is refused without being looked at further.</summary>
    private const int MaxInputLength = 128;

    /// <summary>
    /// Normalizes <paramref name="input"/> into <paramref name="code"/>. False, with an empty code, for anything that is not
    /// a ticket code after trimming, upper-casing and the aliases: the wrong length, a character outside the alphabet
    /// (hyphens, inner spaces and control characters included). Never throws, whatever the input.
    /// </summary>
    public static bool TryNormalize(string? input, out string code)
    {
        code = string.Empty;
        if (string.IsNullOrEmpty(input) || input.Length > MaxInputLength)
        {
            return false;
        }

        var trimmed = input.AsSpan().Trim();
        if (trimmed.Length != Length)
        {
            return false;
        }

        Span<char> chars = stackalloc char[Length];
        for (var i = 0; i < Length; i++)
        {
            var c = char.ToUpperInvariant(trimmed[i]);
            c = c switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                _ => c,
            };
            if (Alphabet.IndexOf(c, StringComparison.Ordinal) < 0)
            {
                return false;
            }

            chars[i] = c;
        }

        code = new string(chars);
        return true;
    }

    /// <summary>The normalized code, or <see langword="null"/> when <paramref name="input"/> is not a ticket code.</summary>
    public static string? Normalize(string? input) => TryNormalize(input, out var code) ? code : null;

    /// <summary>
    /// The first 4 characters of <paramref name="input"/> (trimmed) followed by <c>…</c>, never more, also for short or
    /// malformed input. A character that is not a letter or a digit shows as <c>?</c>, so no control character reaches a log.
    /// </summary>
    public static string Mask(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return "…";
        }

        var trimmed = input.AsSpan().Trim();
        var take = Math.Min(MaskedPrefixLength, trimmed.Length);
        Span<char> prefix = stackalloc char[take];
        for (var i = 0; i < take; i++)
        {
            prefix[i] = char.IsAsciiLetterOrDigit(trimmed[i]) ? trimmed[i] : '?';
        }

        return string.Concat(prefix, "…");
    }
}
