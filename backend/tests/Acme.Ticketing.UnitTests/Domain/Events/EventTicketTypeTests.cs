using System.Globalization;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.TicketTypes;
using Acme.Ticketing.Domain.Venues;

namespace Acme.Ticketing.UnitTests.Domain.Events;

/// <summary>data-model.md "Aggregate rules" #1–#7: the Event aggregate owns its ticket types (research R39).</summary>
public sealed class EventTicketTypeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = Now.AddDays(30);
    private static readonly DateTimeOffset End = Start.AddHours(4);

    [Fact]
    public void Add_creates_a_ticket_type_of_this_event()
    {
        var owner = NewEvent();

        var added = owner.AddTicketType(" General admission ", "Standing area.", 25m, "eur", 300, Start.AddDays(-10), End, Now);

        added.EventId.ShouldBe(owner.Id);
        added.Name.ShouldBe("General admission");
        added.Description.ShouldBe("Standing area.");
        added.Price.ToString(CultureInfo.InvariantCulture).ShouldBe("25.00");
        added.Currency.ShouldBe("EUR");
        added.Quantity.ShouldBe(300);
        owner.TicketTypes.ShouldBe([added]);
        owner.TicketsOffered.ShouldBe(300);
    }

    [Fact]
    public void Ticket_type_changes_leave_the_events_own_fields_version_and_stamps_untouched()
    {
        var owner = NewEvent();
        var (title, version, updatedAt, updatedBy, endsAt) = (owner.Title, owner.Version, owner.UpdatedAt, owner.UpdatedBy, owner.EndsAt);

        var added = Add(owner);
        owner.UpdateTicketType(added.Id, "Renamed", null, 30m, "EUR", 10, null, null, Now);
        owner.RemoveTicketType(added.Id, Now);

        owner.Title.ShouldBe(title);
        owner.Version.ShouldBe(version);
        owner.UpdatedAt.ShouldBe(updatedAt);
        owner.UpdatedBy.ShouldBe(updatedBy);
        owner.EndsAt.ShouldBe(endsAt);
    }

    // Rule #1: the event has not ended (FR-219).
    [Fact]
    public void Add_to_an_ended_event_is_refused()
    {
        var owner = NewEvent();

        ShouldFail(() => Add(owner, now: End), "eventId", "The event has ended; its ticket types can't be changed.");
        owner.TicketTypes.ShouldBeEmpty();
    }

    [Fact]
    public void Add_just_before_the_end_is_allowed()
    {
        Add(NewEvent(), now: End.AddMicroseconds(-1)).ShouldNotBeNull();
    }

    [Fact]
    public void Update_and_remove_on_an_ended_event_are_refused()
    {
        var owner = NewEvent();
        var added = Add(owner);

        ShouldFail(() => owner.UpdateTicketType(added.Id, "Renamed", null, 25m, "EUR", 10, null, null, End.AddDays(1)), "eventId", Event.EndedMessage);
        ShouldFail(() => owner.RemoveTicketType(added.Id, End), "eventId", Event.EndedMessage);
        added.Name.ShouldBe("General admission");
        owner.TicketTypes.Count.ShouldBe(1);
    }

    // Rule #2: field rules.
    [Fact]
    public void Add_checks_the_field_rules()
    {
        ShouldFail(() => Add(NewEvent(), name: " "), "name", "Name is required.");
        ShouldFail(() => Add(NewEvent(), quantity: 0), "quantity", "Quantity must be between 1 and 1000000.");
        ShouldFail(() => Add(NewEvent(), price: 10.005m), "price", "EUR prices can have at most 2 decimal places.");
    }

    // Rule #3: at most 50 ticket types, on create only (FR-213).
    [Fact]
    public void The_51st_ticket_type_is_refused()
    {
        var owner = NewEvent();
        for (var i = 1; i <= Event.MaxTicketTypes; i++)
        {
            Add(owner, name: $"Type {i}", quantity: 1);
        }

        ShouldFail(() => Add(owner, name: "One too many", quantity: 1), "eventId", "An event can have at most 50 ticket types.");
        owner.TicketTypes.Count.ShouldBe(50);
    }

    // Rules are checked in order: the limit (#3) wins over the currency (#4).
    [Fact]
    public void A_51st_ticket_type_in_another_currency_gets_the_limit_error()
    {
        var owner = NewEvent();
        for (var i = 1; i <= Event.MaxTicketTypes; i++)
        {
            Add(owner, name: $"Type {i}", quantity: 1);
        }

        ShouldFail(() => Add(owner, name: "In dollars", currency: "USD", quantity: 1), "eventId", "An event can have at most 50 ticket types.");
        owner.TicketTypes.ShouldAllBe(t => t.Currency == "EUR");
    }

    [Fact]
    public void Updating_one_of_50_ticket_types_is_allowed()
    {
        var owner = NewEvent();
        for (var i = 1; i <= Event.MaxTicketTypes; i++)
        {
            Add(owner, name: $"Type {i}", quantity: 1);
        }

        var first = owner.TicketTypes.First();
        owner.UpdateTicketType(first.Id, "Type 1 renamed", null, 25m, "EUR", 2, null, null, Now).ShouldBeSameAs(first);
        first.Quantity.ShouldBe(2);
    }

    // Rule #4: one currency (FR-215).
    [Fact]
    public void A_different_currency_from_the_others_is_refused()
    {
        var owner = NewEvent();
        Add(owner);

        ShouldFail(() => Add(owner, name: "VIP", currency: "USD"), "currency", "All ticket types of this event use EUR.");
    }

    [Fact]
    public void The_same_currency_in_another_case_is_allowed()
    {
        var owner = NewEvent();
        Add(owner);

        Add(owner, name: "VIP", currency: "eur").Currency.ShouldBe("EUR");
    }

    [Fact]
    public void The_only_ticket_type_may_change_its_currency()
    {
        var owner = NewEvent();
        var only = Add(owner);

        owner.UpdateTicketType(only.Id, only.Name, null, 1500m, "JPY", 10, null, null, Now);

        only.Currency.ShouldBe("JPY");
        only.Price.ToString(CultureInfo.InvariantCulture).ShouldBe("1500");
    }

    [Fact]
    public void Changing_one_currency_while_others_exist_is_refused()
    {
        var owner = NewEvent();
        var first = Add(owner);
        Add(owner, name: "VIP");

        ShouldFail(() => owner.UpdateTicketType(first.Id, first.Name, null, 25m, "USD", 10, null, null, Now), "currency", "All ticket types of this event use EUR.");
        first.Currency.ShouldBe("EUR");
    }

    [Fact]
    public void Removing_the_last_ticket_type_frees_the_currency()
    {
        var owner = NewEvent();
        var only = Add(owner);
        owner.RemoveTicketType(only.Id, Now).ShouldBeTrue();

        Add(owner, currency: "USD").Currency.ShouldBe("USD");
    }

    // Rule #5: the sales period ends with the event (FR-217).
    [Fact]
    public void A_sales_end_after_the_event_end_is_refused()
    {
        ShouldFail(() => Add(NewEvent(), salesEndsAt: End.AddMinutes(1)), "salesEndsAt", "Sales end can't be after the event ends.");
    }

    [Fact]
    public void A_sales_end_at_the_event_end_is_allowed()
    {
        Add(NewEvent(), salesEndsAt: End).SalesEndsAt.ShouldBe(End);
    }

    [Fact]
    public void A_start_only_sales_period_must_start_before_the_event_ends()
    {
        ShouldFail(() => Add(NewEvent(), salesStartsAt: End), "salesStartsAt", "Sales start must be before the event ends.");
        Add(NewEvent(), salesStartsAt: End.AddMinutes(-1)).SalesStartsAt.ShouldBe(End.AddMinutes(-1));
    }

    [Fact]
    public void Sales_times_in_the_past_are_allowed()
    {
        Add(NewEvent(), salesStartsAt: Now.AddDays(-5), salesEndsAt: Now.AddDays(-1)).ShouldNotBeNull();
    }

    // Rule #6: a unique name per event, ignoring case (FR-214).
    [Theory]
    [InlineData("General admission")]
    [InlineData("general ADMISSION")]
    [InlineData("  General admission  ")]
    public void A_name_already_used_in_the_event_is_a_conflict(string name)
    {
        var owner = NewEvent();
        Add(owner);

        var conflict = Should.Throw<DomainConflictException>(() => Add(owner, name: name));

        conflict.Message.ShouldBe("This event already has a ticket type with this name.");
        owner.TicketTypes.Count.ShouldBe(1);
    }

    [Fact]
    public void Renaming_onto_another_ticket_types_name_is_a_conflict()
    {
        var owner = NewEvent();
        Add(owner);
        var vip = Add(owner, name: "VIP");

        Should.Throw<DomainConflictException>(() => owner.UpdateTicketType(vip.Id, "general admission", null, 25m, "EUR", 10, null, null, Now));
        vip.Name.ShouldBe("VIP");
    }

    [Fact]
    public void An_update_may_keep_its_own_name_in_another_case()
    {
        var owner = NewEvent();
        var added = Add(owner);

        owner.UpdateTicketType(added.Id, "GENERAL ADMISSION", null, 25m, "EUR", 10, null, null, Now);

        added.Name.ShouldBe("GENERAL ADMISSION");
    }

    // Rule #7: tickets offered never exceed the venue's capacity (FR-216).
    [Fact]
    public void Exceeding_the_venue_capacity_is_refused_with_the_numbers()
    {
        var owner = NewEvent(NewVenue(capacity: 500));
        Add(owner, quantity: 400);

        ShouldFail(
            () => Add(owner, name: "VIP", quantity: 150),
            "quantity",
            "The venue holds 500 tickets and this event already offers 400; this change would offer 550.");
        owner.TicketsOffered.ShouldBe(400);
    }

    [Fact]
    public void Filling_the_venue_exactly_is_allowed()
    {
        var owner = NewEvent(NewVenue(capacity: 500));
        Add(owner, quantity: 400);

        Add(owner, name: "VIP", quantity: 100);

        owner.TicketsOffered.ShouldBe(500);
    }

    [Fact]
    public void Without_a_venue_there_is_no_capacity_limit()
    {
        var owner = NewEvent();

        Add(owner, quantity: 1_000_000);
        Add(owner, name: "VIP", quantity: 1_000_000);

        owner.TicketsOffered.ShouldBe(2_000_000);
    }

    [Fact]
    public void An_update_counts_the_other_ticket_types_plus_its_new_quantity()
    {
        var owner = NewEvent(NewVenue(capacity: 500));
        var general = Add(owner, quantity: 400);
        Add(owner, name: "VIP", quantity: 50);

        owner.UpdateTicketType(general.Id, general.Name, null, 25m, "EUR", 450, null, null, Now);
        general.Quantity.ShouldBe(450);

        ShouldFail(
            () => owner.UpdateTicketType(general.Id, general.Name, null, 25m, "EUR", 451, null, null, Now),
            "quantity",
            "The venue holds 500 tickets and this event already offers 50; this change would offer 501.");
        general.Quantity.ShouldBe(450);
    }

    // First failure wins.
    [Fact]
    public void An_ended_event_is_reported_before_field_errors()
    {
        ShouldFail(() => Add(NewEvent(), name: " ", now: End), "eventId", Event.EndedMessage);
    }

    [Fact]
    public void Field_errors_are_reported_before_the_limit()
    {
        var owner = NewEvent();
        for (var i = 1; i <= Event.MaxTicketTypes; i++)
        {
            Add(owner, name: $"Type {i}", quantity: 1);
        }

        ShouldFail(() => Add(owner, name: "One too many", quantity: 0), "quantity", TicketType.QuantityMessage);
    }

    [Fact]
    public void The_currency_is_reported_before_the_sales_period_name_and_capacity()
    {
        var owner = NewEvent(NewVenue(capacity: 100));
        Add(owner, quantity: 100);

        ShouldFail(() => Add(owner, currency: "USD", quantity: 100, salesEndsAt: End.AddDays(1)), "currency", "All ticket types of this event use EUR.");
    }

    [Fact]
    public void The_sales_period_is_reported_before_the_name_and_capacity()
    {
        var owner = NewEvent(NewVenue(capacity: 100));
        Add(owner, quantity: 100);

        ShouldFail(() => Add(owner, quantity: 100, salesEndsAt: End.AddDays(1)), "salesEndsAt", "Sales end can't be after the event ends.");
    }

    [Fact]
    public void The_name_conflict_is_reported_before_the_capacity()
    {
        var owner = NewEvent(NewVenue(capacity: 100));
        Add(owner, quantity: 100);

        Should.Throw<DomainConflictException>(() => Add(owner, quantity: 100));
    }

    // Unknown IDs.
    [Fact]
    public void Updating_an_unknown_ticket_type_returns_null()
    {
        var owner = NewEvent();
        Add(owner);

        owner.UpdateTicketType(Guid.CreateVersion7(), "X", null, 1m, "EUR", 1, null, null, Now).ShouldBeNull();
    }

    [Fact]
    public void Removing_an_unknown_ticket_type_returns_false_even_after_the_end()
    {
        var owner = NewEvent();

        owner.RemoveTicketType(Guid.CreateVersion7(), End.AddDays(1)).ShouldBeFalse();
    }

    [Fact]
    public void Remove_drops_the_ticket_type_and_its_quantity()
    {
        var owner = NewEvent();
        var general = Add(owner, quantity: 300);
        Add(owner, name: "VIP", quantity: 50);

        owner.RemoveTicketType(general.Id, Now).ShouldBeTrue();

        owner.TicketTypes.Select(t => t.Name).ShouldBe(["VIP"]);
        owner.TicketsOffered.ShouldBe(50);
    }

    [Fact]
    public void Update_replaces_every_field()
    {
        var owner = NewEvent();
        var added = Add(owner);

        var updated = owner.UpdateTicketType(added.Id, " Renamed ", "Seated.", 30m, "EUR", 20, Now, End, Now);

        updated.ShouldBeSameAs(added);
        added.Name.ShouldBe("Renamed");
        added.Description.ShouldBe("Seated.");
        added.Price.ToString(CultureInfo.InvariantCulture).ShouldBe("30.00");
        added.Quantity.ShouldBe(20);
        added.SalesStartsAt.ShouldBe(Now);
        added.SalesEndsAt.ShouldBe(End);
    }

    private static Event NewEvent(Venue? venue = null) => Event.Create("Spring Jazz Night", null, Start, End, venue, Now);

    private static Venue NewVenue(int capacity) =>
        Venue.Create("Riverside Hall", "Main St 1", null, "Berlin", null, null, "DE", "Europe/Berlin", capacity);

    private static TicketType Add(
        Event owner,
        string name = "General admission",
        decimal price = 25m,
        string currency = "EUR",
        int quantity = 10,
        DateTimeOffset? salesStartsAt = null,
        DateTimeOffset? salesEndsAt = null,
        DateTimeOffset? now = null) =>
        owner.AddTicketType(name, null, price, currency, quantity, salesStartsAt, salesEndsAt, now ?? Now);

    private static void ShouldFail(Action action, string field, string message)
    {
        var exception = Should.Throw<DomainValidationException>(action);
        exception.Field.ShouldBe(field);
        exception.Message.ShouldBe(message);
    }
}
