using Acme.Ticketing.Application.Common;

namespace Acme.Ticketing.UnitTests.Application.Common;

/// <summary>Offset paging without overflow (edge case "a page beyond the last page", FR-025).</summary>
public sealed class PageRequestTests
{
    [Theory]
    [InlineData(1, 20, 0L)]
    [InlineData(2, 20, 20L)]
    [InlineData(3, 100, 200L)]
    public void Skip_is_the_number_of_items_before_the_page(int page, int pageSize, long expected) =>
        new PageRequest(page, pageSize).Skip.ShouldBe(expected);

    [Theory]
    [InlineData(20)]
    [InlineData(100)]
    public void Skip_does_not_overflow_for_the_largest_page_number(int pageSize) =>
        new PageRequest(int.MaxValue, pageSize).Skip.ShouldBe((int.MaxValue - 1L) * pageSize);

    [Theory]
    [InlineData(1, 20, 25, 0)]
    [InlineData(2, 20, 25, 20)]
    [InlineData(3, 20, 25, null)]
    [InlineData(int.MaxValue, 100, 25, null)]
    [InlineData(1, 20, 0, null)]
    public void SkipWithin_returns_null_when_the_page_starts_after_the_last_item(int page, int pageSize, int totalCount, int? expected) =>
        new PageRequest(page, pageSize).SkipWithin(totalCount).ShouldBe(expected);
}
