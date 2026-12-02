using Acme.Ticketing.Application.Venues;
using Acme.Ticketing.Domain.Venues;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Venues;

public sealed class VenueServiceListTests : VenueServiceTestBase
{
    [Fact]
    public async Task List_passes_the_query_to_the_repository_and_maps_the_page()
    {
        var query = new ListVenuesQuery(2, 10, "hall", "berlin", "DE", VenueSortField.City, SortDescending: true);
        IReadOnlyList<Venue> items = [NewVenue("Hall A"), NewVenue("Hall B")];
        Venues.SearchAsync(query, Token).Returns((items, 12));

        var page = await Service.ListAsync(query, Token);

        await Venues.Received(1).SearchAsync(query, Token);
        page.Items.Select(v => v.Name).ShouldBe(["Hall A", "Hall B"]);
        page.Page.ShouldBe(2);
        page.PageSize.ShouldBe(10);
        page.TotalCount.ShouldBe(12);
        page.TotalPages.ShouldBe(2);
        page.Extra.ShouldBeNull();
    }

    [Fact]
    public async Task An_empty_page_keeps_the_total()
    {
        var query = new ListVenuesQuery(9, 20, null, null, null, VenueSortField.Name, SortDescending: false);
        Venues.SearchAsync(query, Token).Returns(((IReadOnlyList<Venue>)[], 3));

        var page = await Service.ListAsync(query, Token);

        page.Items.ShouldBeEmpty();
        page.TotalCount.ShouldBe(3);
    }

    [Fact]
    public async Task A_null_query_is_refused()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => Service.ListAsync(null!, Token));
    }
}
