using Acme.Ticketing.Domain.Reference;

namespace Acme.Ticketing.UnitTests.Domain.Reference;

/// <summary>research R42: ISO 3166-1 alpha-2 country codes.</summary>
public sealed class CountryCodesTests
{
    [Fact]
    public void All_249_assigned_codes_are_listed()
    {
        CountryCodes.All.Count.ShouldBe(249);
        CountryCodes.All.ShouldAllBe(code => code.Length == 2 && code.All(char.IsAsciiLetterUpper));
    }

    [Theory]
    [InlineData("DE", "DE")]
    [InlineData("de", "DE")]
    [InlineData(" DE ", "DE")]
    [InlineData("nl", "NL")]
    [InlineData("us", "US")]
    public void Known_codes_are_trimmed_and_upper_cased(string input, string expected)
    {
        CountryCodes.TryNormalize(input, out var code).ShouldBeTrue();
        code.ShouldBe(expected);
    }

    [Theory]
    [InlineData("XX")]
    [InlineData("D")]
    [InlineData("DEU")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Unknown_codes_are_refused(string? input)
    {
        CountryCodes.TryNormalize(input, out var code).ShouldBeFalse();
        code.ShouldBeEmpty();
    }
}
