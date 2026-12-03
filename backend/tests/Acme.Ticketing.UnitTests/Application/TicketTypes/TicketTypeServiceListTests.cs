using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.TicketTypes;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.TicketTypes;

public sealed class TicketTypeServiceListTests : TicketTypeServiceTestBase
{
    [Fact]
    public async Task List_checks_the_event_and_returns_the_page_with_tickets_offered()
    {
        var owner = NewEvent();
        var general = AddGeneral(owner, quantity: 400);
        var query = new ListTicketTypesQuery(owner.Id, 1, 1, TicketTypeSortField.Price, SortDescending: false);
        IReadOnlyList<TicketType> items = [general];
        Events.ExistsAsync(owner.Id, Token).Returns(true);
        TicketTypes.SearchAsync(query, Token).Returns((items, 2, 450L));

        var page = await Service.ListAsync(query, Token);

        Received.InOrder(() =>
        {
            Events.ExistsAsync(owner.Id, Token);
            TicketTypes.SearchAsync(query, Token);
        });
        page.Items.Select(t => t.Name).ShouldBe(["General admission"]);
        page.Page.ShouldBe(1);
        page.PageSize.ShouldBe(1);
        page.TotalCount.ShouldBe(2);
        page.TotalPages.ShouldBe(2);
        page.Extra.ShouldNotBeNull();
        page.Extra[TicketTypeService.TicketsOfferedMetaKey].ShouldBe(450L);
        TicketTypeService.TicketsOfferedMetaKey.ShouldBe("ticketsOffered");
    }

    [Fact]
    public async Task Mapping_the_page_keeps_the_extra_meta()
    {
        var owner = NewEvent();
        var query = new ListTicketTypesQuery(owner.Id, 1, 20, TicketTypeSortField.Name, SortDescending: true);
        Events.ExistsAsync(owner.Id, Token).Returns(true);
        TicketTypes.SearchAsync(query, Token).Returns(((IReadOnlyList<TicketType>)[], 0, 0L));

        var page = await Service.ListAsync(query, Token);
        var mapped = page.Map(t => t.Name);

        mapped.Extra.ShouldBeSameAs(page.Extra);
        mapped.Extra![TicketTypeService.TicketsOfferedMetaKey].ShouldBe(0L);
        mapped.TotalPages.ShouldBe(0);
    }

    [Fact]
    public async Task List_of_an_unknown_event_throws_not_found_without_searching()
    {
        var eventId = Guid.CreateVersion7();
        var query = new ListTicketTypesQuery(eventId, 1, 20, TicketTypeSortField.Price, SortDescending: false);
        Events.ExistsAsync(eventId, Token).Returns(false);

        await Should.ThrowAsync<NotFoundException>(() => Service.ListAsync(query, Token));

        await TicketTypes.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);
    }

    [Fact]
    public async Task A_null_query_is_refused()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => Service.ListAsync(null!, Token));
    }
}
