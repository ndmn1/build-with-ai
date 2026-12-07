using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.TicketTypes;
using Acme.Ticketing.Domain.Venues;

namespace Acme.Ticketing.UnitTests.Domain.DomainEvents;

/// <summary>Research R113: <c>event.changed</c> carries exactly the kinds that changed; nothing changed raises nothing.</summary>
public sealed class EventChangedDomainEventsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = Now.AddDays(30);
    private static readonly DateTimeOffset End = Start.AddHours(4);

    private static IReadOnlyList<DomainEvent> EventsOf(IRaisesDomainEvents entity) => entity.PendingDomainEvents;

    private static Venue NewVenue(string name = "Riverside Hall", int capacity = 1000) =>
        Venue.Create(name, "Main St 1", null, "Berlin", null, null, "DE", "Europe/Berlin", capacity);

    private static Event NewEvent(Venue? venue = null)
    {
        var created = Event.Create("Spring Concert", "Desc", Start, End, venue, Now);
        ((IRaisesDomainEvents)created).ClearPendingDomainEvents();
        return created;
    }

    private static EventChanged Single(IRaisesDomainEvents entity) => EventsOf(entity).ShouldHaveSingleItem().ShouldBeOfType<EventChanged>();

    [Fact]
    public void Create_raises_nothing()
    {
        var created = Event.Create("Spring Concert", null, Start, End, null, Now);

        EventsOf(created).ShouldBeEmpty();
    }

    [Fact]
    public void Update_that_changes_nothing_raises_nothing()
    {
        var owner = NewEvent();

        owner.Update("Spring Concert", "Other description", Start, End, null, Now);

        EventsOf(owner).ShouldBeEmpty();
    }

    [Fact]
    public void A_new_title_raises_one_event_changed_with_the_title_kind()
    {
        var owner = NewEvent();

        owner.Update("Autumn Concert", "Desc", Start, End, null, Now);

        var raised = Single(owner);
        raised.Type.ShouldBe("event.changed");
        raised.EventId.ShouldBe(owner.Id);
        raised.Kinds.ShouldBe(["title"]);
        raised.OccurredAt.ShouldBe(Now);
    }

    [Fact]
    public void A_new_start_or_end_is_the_dates_kind_once()
    {
        var owner = NewEvent();

        owner.Update("Spring Concert", "Desc", Start.AddDays(1), End.AddDays(2), null, Now);

        Single(owner).Kinds.ShouldBe(["dates"]);
    }

    [Fact]
    public void A_new_venue_is_the_venue_kind_and_removing_it_too()
    {
        var venue = NewVenue();
        var owner = NewEvent();

        owner.Update("Spring Concert", "Desc", Start, End, venue, Now);
        Single(owner).Kinds.ShouldBe(["venue"]);

        ((IRaisesDomainEvents)owner).ClearPendingDomainEvents();
        owner.Update("Spring Concert", "Desc", Start, End, null, Now);
        Single(owner).Kinds.ShouldBe(["venue"]);
    }

    [Fact]
    public void Several_changes_raise_one_event_with_every_changed_kind_in_a_fixed_order()
    {
        var owner = NewEvent();

        owner.Update("Autumn Concert", "Desc", Start.AddDays(1), End.AddDays(1), NewVenue(), Now);

        Single(owner).Kinds.ShouldBe(["title", "dates", "venue"]);
    }

    [Fact]
    public void A_refused_update_raises_nothing()
    {
        var owner = NewEvent();

        Should.Throw<DomainValidationException>(() => owner.Update(string.Empty, null, Start, End, null, Now));

        EventsOf(owner).ShouldBeEmpty();
    }

    [Fact]
    public void Adding_or_removing_a_ticket_type_raises_nothing_on_either_entity()
    {
        var owner = NewEvent();

        var added = owner.AddTicketType("General", null, 25m, "EUR", 100, null, null, Now);
        EventsOf(added).ShouldBeEmpty();
        owner.RemoveTicketType(added.Id, Now).ShouldBeTrue();

        EventsOf(owner).ShouldBeEmpty();
    }

    [Fact]
    public void A_new_price_raises_one_event_changed_with_the_price_kind_on_the_ticket_type()
    {
        var owner = NewEvent();
        var type = owner.AddTicketType("General", null, 25m, "EUR", 100, null, null, Now);

        owner.UpdateTicketType(type.Id, "General", null, 30m, "EUR", 100, null, null, Now);

        var raised = Single(type);
        raised.EventId.ShouldBe(owner.Id);
        raised.Kinds.ShouldBe(["price"]);
        raised.OccurredAt.ShouldBe(Now);
        EventsOf(owner).ShouldBeEmpty();
    }

    [Fact]
    public void A_new_quantity_is_the_capacity_kind_and_both_together_are_listed_once()
    {
        var owner = NewEvent();
        var type = owner.AddTicketType("General", null, 25m, "EUR", 100, null, null, Now);

        owner.UpdateTicketType(type.Id, "General", null, 25m, "EUR", 150, null, null, Now);
        Single(type).Kinds.ShouldBe(["capacity"]);

        ((IRaisesDomainEvents)type).ClearPendingDomainEvents();
        owner.UpdateTicketType(type.Id, "General", null, 26m, "EUR", 200, null, null, Now);
        Single(type).Kinds.ShouldBe(["price", "capacity"]);
    }

    [Fact]
    public void A_ticket_type_update_that_changes_neither_price_nor_capacity_raises_nothing()
    {
        var owner = NewEvent();
        var type = owner.AddTicketType("General", null, 25m, "EUR", 100, null, null, Now);

        owner.UpdateTicketType(type.Id, "Renamed", "New text", 25m, "EUR", 100, Start.AddDays(-5), null, Now);

        EventsOf(type).ShouldBeEmpty();
    }

    [Fact]
    public void A_refused_ticket_type_update_raises_nothing()
    {
        var owner = NewEvent();
        var type = owner.AddTicketType("General", null, 25m, "EUR", 100, null, null, Now);

        Should.Throw<DomainValidationException>(() => owner.UpdateTicketType(type.Id, "General", null, 30m, "EUR", 5, null, null, Now, soldOrHeld: 10));

        EventsOf(type).ShouldBeEmpty();
    }

    [Fact]
    public void The_kind_strings_are_the_contract_values()
    {
        EventChangeKind.All.ShouldBe(["title", "dates", "status", "venue", "price", "capacity"]);
        EventChangeKind.IsValid("price").ShouldBeTrue();
        EventChangeKind.IsValid("Price").ShouldBeFalse();
        EventChangeKind.IsValid("currency").ShouldBeFalse();
    }
}
