using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Domain.Notifications;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Research R128, FR-1221: masks never show the full value, never throw, and match the Domain's audit masks exactly.</summary>
public sealed class ContactMaskTests
{
    [Fact]
    public void An_email_is_masked_in_the_documented_form() =>
        ContactMask.Email("jo@organizer.example").ShouldBe("j***@o***.example");

    [Fact]
    public void A_phone_is_masked_in_the_documented_form() =>
        ContactMask.Phone("+84901234567").ShouldBe("+84 *** ** 67");

    [Theory]
    [InlineData("jo@organizer.example")]
    [InlineData("a@b.co")]
    [InlineData("first.last@mail.sub.example.org")]
    [InlineData("nodomain@localhost")]
    [InlineData("@")]
    [InlineData("noat")]
    [InlineData("x@")]
    [InlineData("@x.com")]
    [InlineData("  ")]
    [InlineData("")]
    [InlineData(null)]
    public void The_email_mask_equals_the_domain_audit_mask(string? email) =>
        ContactMask.Email(email).ShouldBe(ChannelRules.MaskEmail(email));

    [Theory]
    [InlineData("+84901234567")]
    [InlineData("+1 (415) 555-0100")]
    [InlineData("12345")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    public void The_phone_mask_equals_the_domain_audit_mask(string? phone) =>
        ContactMask.Phone(phone).ShouldBe(ChannelRules.MaskPhone(phone));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_to_mask_stays_none(string? value)
    {
        ContactMask.Email(value).ShouldBeNull();
        ContactMask.Phone(value).ShouldBeNull();
        ContactMask.TicketCode(value).ShouldBeNull();
    }

    [Theory]
    [InlineData("@")]
    [InlineData("x@")]
    [InlineData("@x.com")]
    [InlineData("noat")]
    [InlineData("+")]
    [InlineData("123")]
    [InlineData("\u0000\u0001@\u0002.\u0003")]
    public void Odd_inputs_never_throw_and_never_show_the_value(string value)
    {
        ContactMask.Email(value).ShouldNotBeNull().ShouldNotBe(value);
        ContactMask.Phone(value).ShouldNotBeNull().ShouldNotBe(value);
        ContactMask.TicketCode(value).ShouldNotBeNull().ShouldNotBe(value);
    }

    [Fact]
    public void A_very_long_value_gives_a_mask_of_at_most_60_characters()
    {
        var longEmail = new string('a', 200) + "@" + new string('b', 200) + "." + new string('c', 200);
        var longPhone = "+" + new string('9', 400);
        var longCode = new string('Z', 500);

        ContactMask.Email(longEmail)!.Length.ShouldBeLessThanOrEqualTo(60);
        ContactMask.Phone(longPhone)!.Length.ShouldBeLessThanOrEqualTo(60);
        ContactMask.TicketCode(longCode)!.Length.ShouldBeLessThanOrEqualTo(60);
        ContactMask.Email(longEmail).ShouldBe(ChannelRules.MaskEmail(longEmail));
    }

    [Fact]
    public void A_mask_is_never_the_full_value()
    {
        foreach (var email in new[] { "jo@organizer.example", "a@b.co" })
        {
            ContactMask.Email(email).ShouldNotBe(email);
            ContactMask.Email(email)!.ShouldNotContain("organizer");
        }

        ContactMask.Phone("+84901234567")!.ShouldNotContain("90123");
    }

    [Fact]
    public void A_ticket_code_shows_at_most_its_last_two_characters_and_short_codes_nothing()
    {
        ContactMask.TicketCode("TKT-9F3K2M7Q").ShouldBe("***7Q");
        ContactMask.TicketCode("AB12").ShouldBe("***");
    }

    [Fact]
    public void The_channel_dispatch_masks_by_channel()
    {
        ContactMask.For("email", "jo@organizer.example").ShouldBe("j***@o***.example");
        ContactMask.For("sms", "+84901234567").ShouldBe("+84 *** ** 67");
        ContactMask.For("other", "whatever").ShouldBe("***");
        ContactMask.For("email", null).ShouldBeNull();
    }
}
