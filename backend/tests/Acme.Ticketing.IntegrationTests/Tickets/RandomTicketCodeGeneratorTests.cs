using Acme.Ticketing.Infrastructure.Tickets;

namespace Acme.Ticketing.IntegrationTests.Tickets;

/// <summary>data-model.md <c>Ticket.Code</c>, research R61 (T028). Here because UnitTests reference only Domain and Application.</summary>
public sealed class RandomTicketCodeGeneratorTests
{
    private const string CrockfordAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    [Fact]
    public void A_code_is_26_crockford_base32_characters_without_padding()
    {
        var code = new RandomTicketCodeGenerator().NewCode();

        code.Length.ShouldBe(26);
        code.ShouldAllBe(c => CrockfordAlphabet.Contains(c));
        code.ShouldNotContain('=');
    }

    [Fact]
    public void One_hundred_thousand_codes_are_all_distinct()
    {
        var generator = new RandomTicketCodeGenerator();

        var codes = Enumerable.Range(0, 100_000).Select(_ => generator.NewCode()).ToHashSet(StringComparer.Ordinal);

        codes.Count.ShouldBe(100_000);
        codes.ShouldAllBe(c => c.Length == 26);
    }

    [Fact]
    public void The_first_character_carries_only_the_top_three_bits()
    {
        var generator = new RandomTicketCodeGenerator();

        Enumerable.Range(0, 2_000).Select(_ => generator.NewCode()[0]).ShouldAllBe(c => c >= '0' && c <= '7');
    }
}
