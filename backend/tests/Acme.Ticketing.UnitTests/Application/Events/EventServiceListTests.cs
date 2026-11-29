using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Events;

public sealed class EventServiceListTests : EventServiceTestBase
{
    [Fact]
    public async Task List_passes_the_query_to_the_repository_and_maps_the_page()
    {
        var query = new ListEventsQuery(2, 10, "jazz", Now, Now.AddDays(60), EventSortField.Title, SortDescending: true);
        var items = new[] { NewEvent("Jazz A"), NewEvent("Jazz B") };
        Repository.SearchAsync(query, Token).Returns((items, 12));

        var page = await Service.ListAsync(query, Token);

        await Repository.Received(1).SearchAsync(query, Token);
        page.Items.Select(e => e.Title).ShouldBe(["Jazz A", "Jazz B"]);
        page.Items[0].Id.ShouldBe(items[0].Id);
        page.Page.ShouldBe(2);
        page.PageSize.ShouldBe(10);
        page.TotalCount.ShouldBe(12);
        page.TotalPages.ShouldBe(2);
    }

    [Theory]
    [InlineData(0, 20, 0)]
    [InlineData(1, 20, 1)]
    [InlineData(20, 20, 1)]
    [InlineData(21, 20, 2)]
    [InlineData(25, 20, 2)]
    [InlineData(100, 100, 1)]
    [InlineData(101, 100, 2)]
    public async Task Total_pages_is_computed_from_the_total_count(int totalCount, int pageSize, int expectedPages)
    {
        var query = new ListEventsQuery(1, pageSize, null, null, null, EventSortField.StartsAt, SortDescending: false);
        Repository.SearchAsync(query, Token).Returns((Array.Empty<Event>(), totalCount));

        var page = await Service.ListAsync(query, Token);

        page.TotalPages.ShouldBe(expectedPages);
    }

    [Fact]
    public async Task A_page_beyond_the_last_is_empty_with_correct_paging()
    {
        var query = new ListEventsQuery(5, 20, null, null, null, EventSortField.StartsAt, SortDescending: false);
        Repository.SearchAsync(query, Token).Returns((Array.Empty<Event>(), 25));

        var page = await Service.ListAsync(query, Token);

        page.Items.ShouldBeEmpty();
        page.Page.ShouldBe(5);
        page.TotalCount.ShouldBe(25);
        page.TotalPages.ShouldBe(2);
    }
}
