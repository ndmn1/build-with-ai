using System.Globalization;
using Acme.Ticketing.Domain.Reference;

namespace Acme.Ticketing.UnitTests.Domain.Reference;

/// <summary>research R42, R43: ISO 4217 currency codes, minor units and price scale.</summary>
public sealed class CurrencyCodesTests
{
    [Theory]
    [InlineData("EUR", 2)]
    [InlineData("JPY", 0)]
    [InlineData("KWD", 3)]
    [InlineData("CLF", 4)]
    [InlineData("USD", 2)]
    public void Minor_units_follow_iso_4217(string currency, int units)
    {
        CurrencyCodes.MinorUnitsOf(currency).ShouldBe(units);
    }

    [Fact]
    public void Max_minor_units_covers_every_listed_currency()
    {
        CurrencyCodes.All.Max(CurrencyCodes.MinorUnitsOf).ShouldBe(CurrencyCodes.MaxMinorUnits);
    }

    [Theory]
    [InlineData("eur", "EUR")]
    [InlineData(" EUR ", "EUR")]
    [InlineData("jpy", "JPY")]
    public void Known_codes_are_trimmed_and_upper_cased(string input, string expected)
    {
        CurrencyCodes.TryNormalize(input, out var code).ShouldBeTrue();
        code.ShouldBe(expected);
    }

    [Theory]
    [InlineData("XTS")]
    [InlineData("XXX")]
    [InlineData("XDR")]
    [InlineData("XAU")]
    [InlineData("BGN")]
    [InlineData("ABC")]
    [InlineData("EU")]
    [InlineData("")]
    [InlineData(null)]
    public void Test_metal_withdrawn_and_unknown_codes_are_refused(string? input)
    {
        CurrencyCodes.TryNormalize(input, out var code).ShouldBeFalse();
        code.ShouldBeEmpty();
    }

    [Fact]
    public void Minor_units_of_an_unknown_currency_throws()
    {
        Should.Throw<ArgumentException>(() => CurrencyCodes.MinorUnitsOf("XXX"));
    }

    [Theory]
    [InlineData("10.500", "EUR", true)]
    [InlineData("10.50", "EUR", true)]
    [InlineData("10", "EUR", true)]
    [InlineData("10.005", "EUR", false)]
    [InlineData("10.5", "JPY", false)]
    [InlineData("1500.0", "JPY", true)]
    [InlineData("1.500", "KWD", true)]
    [InlineData("1.5005", "KWD", false)]
    public void Scale_is_valid_when_no_significant_decimals_exceed_the_minor_units(string price, string currency, bool valid)
    {
        CurrencyCodes.HasValidScale(decimal.Parse(price, CultureInfo.InvariantCulture), currency).ShouldBe(valid);
    }

    [Theory]
    [InlineData("25", "EUR", "25.00")]
    [InlineData("10.500", "EUR", "10.50")]
    [InlineData("1500", "JPY", "1500")]
    [InlineData("1500.0", "JPY", "1500")]
    [InlineData("1.5", "KWD", "1.500")]
    [InlineData("0", "EUR", "0.00")]
    public void Normalize_scale_gives_exactly_the_minor_units(string price, string currency, string expected)
    {
        CurrencyCodes.NormalizeScale(decimal.Parse(price, CultureInfo.InvariantCulture), currency)
            .ToString(CultureInfo.InvariantCulture)
            .ShouldBe(expected);
    }
}
