using Acme.Ticketing.Application.CheckIns;

namespace Acme.Ticketing.UnitTests.Application.CheckIns;

/// <summary>Data-model.md "Options", feature 006 research R90, CB-04: the check-in period settings fail at startup naming the key.</summary>
public sealed class CheckInOptionsValidatorTests
{
    private static readonly CheckInOptionsValidator Validator = new();

    [Fact]
    public void The_defaults_are_240_minutes_either_side_and_valid()
    {
        var options = new CheckInOptions();

        options.OpenBeforeStartMinutes.ShouldBe(240);
        options.CloseAfterEndMinutes.ShouldBe(240);
        Validator.Validate(null, options).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10_080)]
    public void Values_from_0_to_10080_are_valid(int minutes)
    {
        Validator.Validate(null, new CheckInOptions { OpenBeforeStartMinutes = minutes, CloseAfterEndMinutes = minutes }).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10_081)]
    public void Each_key_fails_just_outside_the_range_and_names_the_full_key(int minutes)
    {
        var open = Validator.Validate(null, new CheckInOptions { OpenBeforeStartMinutes = minutes });
        var close = Validator.Validate(null, new CheckInOptions { CloseAfterEndMinutes = minutes });

        open.Failed.ShouldBeTrue();
        open.Failures.ShouldHaveSingleItem().ShouldContain("CheckIn:OpenBeforeStartMinutes");
        close.Failed.ShouldBeTrue();
        close.Failures.ShouldHaveSingleItem().ShouldContain("CheckIn:CloseAfterEndMinutes");
    }

    [Fact]
    public void Both_bad_keys_are_reported_together()
    {
        var result = Validator.Validate(null, new CheckInOptions { OpenBeforeStartMinutes = -5, CloseAfterEndMinutes = 99_999 });

        result.Failures.ShouldNotBeNull().Count().ShouldBe(2);
    }
}
