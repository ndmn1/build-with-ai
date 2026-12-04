using System.Security.Cryptography;
using Acme.Ticketing.Domain.CheckIns;

namespace Acme.Ticketing.UnitTests.Domain.CheckIns;

/// <summary>Feature 006 research R86: normalizing and masking the ticket code in one place.</summary>
public sealed class TicketCodeFormatTests
{
    private const string Code = "01HZX3K9M2Q7V8W4R6T5Y0B1CD";

    private static string NewCode()
    {
        var chars = new char[TicketCodeFormat.Length];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = TicketCodeFormat.Alphabet[RandomNumberGenerator.GetInt32(TicketCodeFormat.Alphabet.Length)];
        }

        return new string(chars);
    }

    [Fact]
    public void A_generated_code_round_trips()
    {
        for (var i = 0; i < 100; i++)
        {
            var code = NewCode();

            TicketCodeFormat.TryNormalize(code, out var normalized).ShouldBeTrue();
            normalized.ShouldBe(code);
            TicketCodeFormat.Normalize(code).ShouldBe(code);
        }
    }

    [Theory]
    [InlineData("  01HZX3K9M2Q7V8W4R6T5Y0B1CD  ")]
    [InlineData("\t01HZX3K9M2Q7V8W4R6T5Y0B1CD\n")]
    [InlineData("01hzx3k9m2q7v8w4r6t5y0b1cd")]
    [InlineData("01HzX3k9M2q7V8w4R6t5Y0b1Cd")]
    public void Surrounding_spaces_and_lower_case_normalize_to_the_same_code(string input)
    {
        TicketCodeFormat.TryNormalize(input, out var code).ShouldBeTrue();

        code.ShouldBe(Code);
    }

    [Fact]
    public void Crockford_aliases_apply()
    {
        // O is 0, and I and L are 1, in either case.
        TicketCodeFormat.Normalize("O1HZX3K9M2Q7V8W4R6T5Y0B1CD").ShouldBe(Code);
        TicketCodeFormat.Normalize("oLHZX3K9M2Q7V8W4R6T5Y0B1CD").ShouldBe(Code);
        TicketCodeFormat.Normalize("0IHZX3K9M2Q7V8W4R6T5Y0B1CD").ShouldBe(Code);
        TicketCodeFormat.Normalize("0lHZX3K9M2Q7V8W4R6T5Y0B1CD").ShouldBe(Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("01HZX3K9M2Q7V8W4R6T5Y0B1C")]
    [InlineData("01HZX3K9M2Q7V8W4R6T5Y0B1CDE")]
    [InlineData("01HZX3K9M2Q7V8W4R6T5Y0B1CU")]
    [InlineData("01HZX3K9-2Q7V8W4R6T5Y0B1CD")]
    [InlineData("01HZX3K9 2Q7V8W4R6T5Y0B1CD")]
    [InlineData("01HZX3K9\u00002Q7V8W4R6T5Y0B1CD")]
    [InlineData("01HZX3K9\n2Q7V8W4R6T5Y0B1CD")]
    [InlineData("01HZX3K9M2Q7V8W4R6T5Y0B1É")]
    public void Anything_that_is_not_a_code_fails_without_throwing(string? input)
    {
        TicketCodeFormat.TryNormalize(input, out var code).ShouldBeFalse();

        code.ShouldBeEmpty();
        TicketCodeFormat.Normalize(input).ShouldBeNull();
    }

    [Fact]
    public void A_huge_input_fails_without_throwing_or_being_scanned()
    {
        TicketCodeFormat.TryNormalize(new string('A', 10_000), out _).ShouldBeFalse();
        TicketCodeFormat.TryNormalize(new string(' ', 10_000) + Code, out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("01HZX3K9M2Q7V8W4R6T5Y0B1CD", "01HZ…")]
    [InlineData("  01hzx3k9m2q7v8w4r6t5y0b1cd", "01hz…")]
    [InlineData("AB", "AB…")]
    [InlineData("A", "A…")]
    [InlineData("", "…")]
    [InlineData("   ", "…")]
    [InlineData(null, "…")]
    public void Mask_returns_at_most_the_first_four_characters_plus_an_ellipsis(string? input, string expected)
    {
        TicketCodeFormat.Mask(input).ShouldBe(expected);
    }

    [Fact]
    public void Mask_never_shows_a_control_character_and_never_more_than_four()
    {
        TicketCodeFormat.Mask("a\nb\u0000c-d-e-f").ShouldBe("a?b?…");
        TicketCodeFormat.Mask(new string('x', 5_000)).ShouldBe("xxxx…");
        TicketCodeFormat.Mask(Code).ShouldNotContain(Code[4..]);
    }

    [Fact]
    public void The_alphabet_has_32_characters_without_i_l_o_and_u()
    {
        TicketCodeFormat.Alphabet.Length.ShouldBe(32);
        TicketCodeFormat.Alphabet.ShouldNotContain("I");
        TicketCodeFormat.Alphabet.ShouldNotContain("L");
        TicketCodeFormat.Alphabet.ShouldNotContain("O");
        TicketCodeFormat.Alphabet.ShouldNotContain("U");
        TicketCodeFormat.Length.ShouldBe(26);
    }
}
