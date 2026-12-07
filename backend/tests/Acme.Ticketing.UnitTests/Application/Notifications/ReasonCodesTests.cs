using Acme.Ticketing.Application.Notifications;

namespace Acme.Ticketing.UnitTests.Application.Notifications;

/// <summary>Data-model.md <c>notification_messages.reason</c>: a fixed list.</summary>
public sealed class ReasonCodesTests
{
    [Fact]
    public void The_list_is_the_fixed_one()
    {
        ReasonCodes.All.ShouldBe(
            [
                "channel-off", "notifications-off", "no-contact", "organizer-suspended", "data-erased", "daily-cap",
                "invalid-recipient", "sender-refused", "provider-rejected", "provider-unavailable", "timeout", "attempts-exhausted", "expired",
            ],
            ignoreOrder: true);
        ReasonCodes.All.ShouldAllBe(r => r.Length <= 30);
    }

    [Fact]
    public void Only_listed_codes_are_known()
    {
        ReasonCodes.IsKnown(ReasonCodes.DailyCap).ShouldBeTrue();
        ReasonCodes.IsKnown("a@b.example").ShouldBeFalse();
        ReasonCodes.IsKnown(null).ShouldBeFalse();
    }
}
