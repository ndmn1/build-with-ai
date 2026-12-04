using System.Collections.Frozen;

namespace Acme.Ticketing.Domain.Reference;

/// <summary>
/// Active ISO 4217 currency codes and their minor units (research R42, R43). Funds, precious metals,
/// <c>XDR</c>, the bond-market units and the test and "no currency" codes <c>XTS</c> and <c>XXX</c> are left out,
/// because a ticket can't be priced in them. <c>CLF</c> and <c>UYW</c> (4 minor units) are kept: they are unit
/// of account codes used for real prices. Withdrawn codes (<c>ANG</c>, <c>BGN</c>, <c>HRK</c>, <c>SLL</c>, <c>ZWL</c>, …)
/// are not listed.
/// </summary>
public static class CurrencyCodes
{
    /// <summary>The most minor units any listed currency has; the database check allows this scale.</summary>
    public const int MaxMinorUnits = 4;

    /// <summary>Two minor units, the usual case.</summary>
    private const string TwoMinorUnits =
        "AED AFN ALL AMD AOA ARS AUD AWG AZN BAM BBD BDT BMD BND BOB BRL " +
        "BSD BTN BWP BYN BZD CAD CDF CHF CNY COP CRC CUP CVE CZK DKK DOP " +
        "DZD EGP ERN ETB EUR FJD FKP GBP GEL GHS GIP GMD GTQ GYD HKD HNL " +
        "HTG HUF IDR ILS INR IRR JMD KES KGS KHR KPW KYD KZT LAK LBP LKR " +
        "LRD LSL MAD MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN MYR MZN " +
        "NAD NGN NIO NOK NPR NZD PAB PEN PGK PHP PKR PLN QAR RON RSD RUB " +
        "SAR SBD SCR SDG SEK SGD SHP SLE SOS SRD SSP STN SVC SYP SZL THB " +
        "TJS TMT TOP TRY TTD TWD TZS UAH USD UYU UZS VED VES WST XCD XCG " +
        "YER ZAR ZMW ZWG";

    private const string NoMinorUnits = "BIF CLP DJF GNF ISK JPY KMF KRW PYG RWF UGX VND VUV XAF XOF XPF";

    private const string ThreeMinorUnits = "BHD IQD JOD KWD LYD OMR TND";

    private const string FourMinorUnits = "CLF UYW";

    private static readonly FrozenDictionary<string, int> MinorUnits = new[]
        {
            (Codes: TwoMinorUnits, Units: 2),
            (Codes: NoMinorUnits, Units: 0),
            (Codes: ThreeMinorUnits, Units: 3),
            (Codes: FourMinorUnits, Units: MaxMinorUnits),
        }
        .SelectMany(group => group.Codes.Split(' ').Select(code => (Code: code, group.Units)))
        .ToFrozenDictionary(entry => entry.Code, entry => entry.Units, StringComparer.Ordinal);

    /// <summary>Every listed code, upper-case.</summary>
    public static IReadOnlyCollection<string> All => MinorUnits.Keys;

    /// <summary>
    /// Trims and upper-cases <paramref name="input"/> and returns true when it is a listed code
    /// (<c>eur</c> → <c>EUR</c>). Unknown, blank and <see langword="null"/> input gives false.
    /// </summary>
    public static bool TryNormalize(string? input, out string code)
    {
        var candidate = input?.Trim().ToUpperInvariant() ?? string.Empty;
        if (MinorUnits.ContainsKey(candidate))
        {
            code = candidate;
            return true;
        }

        code = string.Empty;
        return false;
    }

    /// <summary>The number of decimal places prices in <paramref name="currency"/> may have.</summary>
    /// <exception cref="ArgumentException">The currency is not listed; normalize it first.</exception>
    public static int MinorUnitsOf(string currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        return MinorUnits.TryGetValue(currency, out var units)
            ? units
            : throw new ArgumentException($"Unknown currency '{currency}'.", nameof(currency));
    }

    /// <summary>
    /// True when <paramref name="price"/> has no more significant decimal places than <paramref name="currency"/>
    /// allows. Trailing zeros don't count: <c>10.500</c> EUR is valid, <c>10.005</c> EUR and <c>10.5</c> JPY are not.
    /// </summary>
    public static bool HasValidScale(decimal price, string currency) =>
        decimal.Round(price, MinorUnitsOf(currency)) == price;

    /// <summary>
    /// <paramref name="amount"/> as a whole number of the currency's minor units, as payment providers expect them
    /// (<c>75.00</c> EUR → <c>7500</c>, <c>1500</c> JPY → <c>1500</c>; feature 004 research R58).
    /// </summary>
    /// <exception cref="ArgumentException">The amount has more decimal places than the currency allows.</exception>
    public static long ToMinorUnits(decimal amount, string currency)
    {
        if (!HasValidScale(amount, currency))
        {
            throw new ArgumentException($"{amount} has more decimal places than {currency} allows.", nameof(amount));
        }

        var factor = 1m;
        for (var i = 0; i < MinorUnitsOf(currency); i++)
        {
            factor *= 10;
        }

        return (long)(amount * factor);
    }

    /// <summary>
    /// <paramref name="price"/> with exactly the currency's number of decimal places (<c>25</c> → <c>25.00</c> EUR,
    /// <c>1500.0</c> → <c>1500</c> JPY), so it reads the same in the API, the database and audit records (R43).
    /// Call <see cref="HasValidScale"/> first: extra significant decimals would be rounded away.
    /// </summary>
    public static decimal NormalizeScale(decimal price, string currency)
    {
        var units = MinorUnitsOf(currency);

        // Round lowers the scale to at most `units`; adding a zero with that scale raises it to exactly `units`.
        return decimal.Round(price, units) + new decimal(0, 0, 0, isNegative: false, scale: (byte)units);
    }
}
