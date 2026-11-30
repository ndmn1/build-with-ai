using Acme.Ticketing.Application.Identity;

namespace Acme.Ticketing.UnitTests.Application.Identity;

/// <summary>data-model.md ICurrentUser.UserId, ICurrentUser.DisplayName and CurrentUser (research R26).</summary>
public sealed class CurrentUserTests
{
    [Fact]
    public void Reports_the_system_actor_until_a_user_is_set()
    {
        var user = new CurrentUser();

        user.UserId.ShouldBe("system");
        user.UserId.ShouldBe(CurrentUser.SystemUserId);
        user.DisplayName.ShouldBeNull();
        user.IsSet.ShouldBeFalse();
    }

    [Fact]
    public void Use_sets_the_identifier_and_display_name()
    {
        var user = new CurrentUser();

        user.Use("ada", "Ada Lovelace");

        user.UserId.ShouldBe("ada");
        user.DisplayName.ShouldBe("Ada Lovelace");
        user.IsSet.ShouldBeTrue();
    }

    [Fact]
    public void Use_accepts_no_display_name()
    {
        var user = new CurrentUser();

        user.Use("ada", null);

        user.UserId.ShouldBe("ada");
        user.DisplayName.ShouldBeNull();
    }

    [Fact]
    public void A_second_use_in_the_same_scope_throws_and_keeps_the_first_user()
    {
        var user = new CurrentUser();
        user.Use("ada", "Ada Lovelace");

        Should.Throw<InvalidOperationException>(() => user.Use("mallory", "Mallory"));

        user.UserId.ShouldBe("ada");
        user.DisplayName.ShouldBe("Ada Lovelace");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_user_identifier_is_refused(string? userId)
    {
        var user = new CurrentUser();

        Should.Throw<ArgumentException>(() => user.Use(userId!, "Ada"));
        user.UserId.ShouldBe("system");
    }
}
