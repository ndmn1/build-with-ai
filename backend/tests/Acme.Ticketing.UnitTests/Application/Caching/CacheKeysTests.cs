using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Application.Venues;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>Research R98, FR-1105: the key grammar with the tenant first, and a canonical list form that covers every property of the list queries.</summary>
public sealed class CacheKeysTests
{
    private static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000002");
    private static readonly Guid Id = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01");
    private static readonly DateTimeOffset Moment = new(2026, 12, 5, 10, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void An_entry_key_starts_with_the_tenant_in_literal_braces()
    {
        CacheKeys.Venue(Tenant, Id).Key.ShouldBe($"{{{Tenant}}}:venues:venue:{Id}");
        CacheKeys.Event(Tenant, Id).Key.ShouldBe($"{{{Tenant}}}:events:event:{Id}");
        CacheKeys.TicketType(Tenant, Id, Id).Key.ShouldBe($"{{{Tenant}}}:ticket-types:ticket-type:{Id}");
    }

    [Fact]
    public void A_list_key_ends_with_a_43_character_base64url_hash()
    {
        var key = CacheKeys.EventList(Tenant, EventQuery()).Key;

        key.ShouldStartWith($"{{{Tenant}}}:events:event:list:");
        var hash = key[(key.LastIndexOf(':') + 1)..];
        hash.Length.ShouldBe(43);
        hash.ShouldAllBe(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');
    }

    [Fact]
    public void A_scope_key_has_the_tenant_module_name_and_epoch()
    {
        CacheKeys.VenuesScope(Tenant).Key(0).ShouldBe($"{{{Tenant}}}:venues:scope:venues:e0");
        CacheKeys.EventsScope(Tenant).Key(7).ShouldBe($"{{{Tenant}}}:events:scope:events:e7");
        CacheKeys.TicketTypesScope(Tenant, Id).Key(3).ShouldBe($"{{{Tenant}}}:ticket-types:scope:ticket-types:{Id}:e3");
    }

    [Fact]
    public void Two_tenants_with_the_same_id_and_query_never_share_a_key()
    {
        CacheKeys.Event(Tenant, Id).Key.ShouldNotBe(CacheKeys.Event(OtherTenant, Id).Key);
        CacheKeys.EventList(Tenant, EventQuery()).Key.ShouldNotBe(CacheKeys.EventList(OtherTenant, EventQuery()).Key);
        CacheKeys.EventsScope(Tenant).Key(0).ShouldNotBe(CacheKeys.EventsScope(OtherTenant).Key(0));
    }

    [Fact]
    public void The_canonical_form_is_sorted_by_name_and_formats_values_invariantly()
    {
        var form = CacheKeys.CanonicalForm(EventQuery() with { Title = "a|b=c", StartsFrom = Moment });

        form.ShouldBe(
            $"Page=1|PageSize=20|SortDescending=False|SortField=StartsAt|StartsFrom=2026-12-05T08:00:00.0000000Z|StartsTo=|Title=a%7Cb%3Dc|VenueId=");
    }

    public static TheoryData<string> EventProperties() => [.. EventMutations.Keys];

    public static TheoryData<string> VenueProperties() => [.. VenueMutations.Keys];

    public static TheoryData<string> TicketTypeProperties() => [.. TicketTypeMutations.Keys];

    [Fact]
    public void The_mutation_tables_cover_every_public_property_of_the_three_queries()
    {
        EventMutations.Keys.Order().ShouldBe(typeof(ListEventsQuery).GetProperties().Select(p => p.Name).Order());
        VenueMutations.Keys.Order().ShouldBe(typeof(ListVenuesQuery).GetProperties().Select(p => p.Name).Order());
        TicketTypeMutations.Keys.Order().ShouldBe(typeof(ListTicketTypesQuery).GetProperties().Select(p => p.Name).Order());
    }

    [Theory]
    [MemberData(nameof(EventProperties))]
    public void Events_queries_differing_in_one_property_get_different_hashes(string property) =>
        CacheKeys.QueryHash(EventMutations[property](EventQuery())).ShouldNotBe(CacheKeys.QueryHash(EventQuery()));

    [Theory]
    [MemberData(nameof(VenueProperties))]
    public void Venue_queries_differing_in_one_property_get_different_hashes(string property) =>
        CacheKeys.QueryHash(VenueMutations[property](VenueQuery())).ShouldNotBe(CacheKeys.QueryHash(VenueQuery()));

    [Theory]
    [MemberData(nameof(TicketTypeProperties))]
    public void Ticket_type_queries_differing_in_one_property_get_different_hashes(string property) =>
        CacheKeys.QueryHash(TicketTypeMutations[property](TicketTypeQuery())).ShouldNotBe(CacheKeys.QueryHash(TicketTypeQuery()));

    [Fact]
    public void Equal_queries_get_equal_hashes() =>
        CacheKeys.QueryHash(EventQuery()).ShouldBe(CacheKeys.QueryHash(EventQuery()));

    private static ListEventsQuery EventQuery() => new(1, 20, null, null, null, EventSortField.StartsAt, false);

    private static ListVenuesQuery VenueQuery() => new(1, 20, null, null, null, VenueSortField.Name, false);

    private static ListTicketTypesQuery TicketTypeQuery() => new(Id, 1, 20, TicketTypeSortField.Price, false);

    private static readonly Dictionary<string, Func<ListEventsQuery, ListEventsQuery>> EventMutations = new()
    {
        [nameof(ListEventsQuery.Page)] = q => q with { Page = 2 },
        [nameof(ListEventsQuery.PageSize)] = q => q with { PageSize = 50 },
        [nameof(ListEventsQuery.Title)] = q => q with { Title = "jazz" },
        [nameof(ListEventsQuery.StartsFrom)] = q => q with { StartsFrom = Moment },
        [nameof(ListEventsQuery.StartsTo)] = q => q with { StartsTo = Moment },
        [nameof(ListEventsQuery.SortField)] = q => q with { SortField = EventSortField.Title },
        [nameof(ListEventsQuery.SortDescending)] = q => q with { SortDescending = true },
        [nameof(ListEventsQuery.VenueId)] = q => q with { VenueId = Id },
    };

    private static readonly Dictionary<string, Func<ListVenuesQuery, ListVenuesQuery>> VenueMutations = new()
    {
        [nameof(ListVenuesQuery.Page)] = q => q with { Page = 2 },
        [nameof(ListVenuesQuery.PageSize)] = q => q with { PageSize = 50 },
        [nameof(ListVenuesQuery.Name)] = q => q with { Name = "hall" },
        [nameof(ListVenuesQuery.City)] = q => q with { City = "Berlin" },
        [nameof(ListVenuesQuery.Country)] = q => q with { Country = "DE" },
        [nameof(ListVenuesQuery.SortField)] = q => q with { SortField = VenueSortField.City },
        [nameof(ListVenuesQuery.SortDescending)] = q => q with { SortDescending = true },
    };

    private static readonly Dictionary<string, Func<ListTicketTypesQuery, ListTicketTypesQuery>> TicketTypeMutations = new()
    {
        [nameof(ListTicketTypesQuery.EventId)] = q => q with { EventId = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e02") },
        [nameof(ListTicketTypesQuery.Page)] = q => q with { Page = 2 },
        [nameof(ListTicketTypesQuery.PageSize)] = q => q with { PageSize = 50 },
        [nameof(ListTicketTypesQuery.SortField)] = q => q with { SortField = TicketTypeSortField.Name },
        [nameof(ListTicketTypesQuery.SortDescending)] = q => q with { SortDescending = true },
    };
}
