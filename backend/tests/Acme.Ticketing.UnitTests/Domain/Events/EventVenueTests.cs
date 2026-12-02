using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Venues;

namespace Acme.Ticketing.UnitTests.Domain.Events;

/// <summary>data-model.md "Changes to Event": the venue on create and update (FR-208, FR-210) and the end vs sales period (FR-217).</summary>
public sealed class EventVenueTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = Now.AddDays(30);
    private static readonly DateTimeOffset End = Start.AddHours(4);

    [Fact]
    public void Create_with_a_venue_sets_the_venue()
    {
        var venue = NewVenue();

        var created = Event.Create("Gig", null, Start, End, venue, Now);

        created.VenueId.ShouldBe(venue.Id);
        created.Venue.ShouldBeSameAs(venue);
        created.TicketTypes.ShouldBeEmpty();
        created.TicketsOffered.ShouldBe(0);
    }

    [Fact]
    public void Create_without_a_venue_has_none()
    {
        var created = Event.Create("Gig", null, Start, End, null, Now);

        created.VenueId.ShouldBeNull();
        created.Venue.ShouldBeNull();
    }

    [Fact]
    public void Create_with_a_venue_still_checks_the_feature_001_rules()
    {
        var exception = Should.Throw<DomainValidationException>(() => Event.Create(" ", null, Start, End, NewVenue(), Now));

        exception.Field.ShouldBe("title");
    }

    [Fact]
    public void Update_to_a_venue_sets_it()
    {
        var updated = Event.Create("Gig", null, Start, End, null, Now);
        var venue = NewVenue();

        updated.Update("Gig", null, Start, End, venue, Now);

        updated.VenueId.ShouldBe(venue.Id);
        updated.Venue.ShouldBeSameAs(venue);
    }

    [Fact]
    public void Update_with_no_venue_removes_it()
    {
        var updated = Event.Create("Gig", null, Start, End, NewVenue(), Now);

        updated.Update("Gig", null, Start, End, null, Now);

        updated.VenueId.ShouldBeNull();
        updated.Venue.ShouldBeNull();
    }

    [Fact]
    public void Update_to_a_venue_that_holds_fewer_tickets_than_offered_is_refused_and_changes_nothing()
    {
        var original = NewVenue("Big Hall", 1000);
        var updated = Event.Create("Gig", null, Start, End, original, Now);
        updated.AddTicketType("General admission", null, 25m, "EUR", 600, null, null, Now);
        updated.AddTicketType("VIP", null, 80m, "EUR", 200, null, null, Now);

        var exception = Should.Throw<DomainValidationException>(
            () => updated.Update("Renamed", null, Start, End, NewVenue("Small Hall", 500), Now));

        exception.Field.ShouldBe("venueId");
        exception.Message.ShouldBe("The event offers 800 tickets but the venue holds 500.");
        updated.VenueId.ShouldBe(original.Id);
        updated.Title.ShouldBe("Gig");
    }

    [Fact]
    public void Update_to_a_venue_that_holds_exactly_the_tickets_offered_is_allowed()
    {
        var updated = Event.Create("Gig", null, Start, End, null, Now);
        updated.AddTicketType("General admission", null, 25m, "EUR", 500, null, null, Now);
        var venue = NewVenue(capacity: 500);

        updated.Update("Gig", null, Start, End, venue, Now);

        updated.VenueId.ShouldBe(venue.Id);
    }

    [Fact]
    public void Removing_the_venue_lifts_the_capacity_limit()
    {
        var updated = Event.Create("Gig", null, Start, End, NewVenue(capacity: 100), Now);
        updated.AddTicketType("General admission", null, 25m, "EUR", 100, null, null, Now);
        updated.Update("Gig", null, Start, End, null, Now);

        updated.AddTicketType("VIP", null, 80m, "EUR", 10_000, null, null, Now);

        updated.TicketsOffered.ShouldBe(10_100);
    }

    [Fact]
    public void Moving_the_end_before_a_sales_end_is_refused_naming_the_ticket_type()
    {
        var updated = Event.Create("Gig", null, Start, End, null, Now);
        updated.AddTicketType("Early bird", null, 15m, "EUR", 50, null, End.AddHours(-1), Now);

        var exception = Should.Throw<DomainValidationException>(
            () => updated.Update("Gig", null, Start, End.AddHours(-2), null, Now));

        exception.Field.ShouldBe("endsAt");
        exception.Message.ShouldBe("End can't be before the sales end of ticket type 'Early bird'.");
        updated.EndsAt.ShouldBe(End);
    }

    [Fact]
    public void Moving_the_end_onto_a_sales_end_is_allowed()
    {
        var updated = Event.Create("Gig", null, Start, End, null, Now);
        updated.AddTicketType("Early bird", null, 15m, "EUR", 50, null, End.AddHours(-1), Now);

        updated.Update("Gig", null, Start, End.AddHours(-1), null, Now);

        updated.EndsAt.ShouldBe(End.AddHours(-1));
    }

    [Fact]
    public void Moving_the_end_onto_a_start_only_sales_start_is_refused()
    {
        var updated = Event.Create("Gig", null, Start, End, null, Now);
        updated.AddTicketType("Early bird", null, 15m, "EUR", 50, Start.AddHours(1), null, Now);

        var exception = Should.Throw<DomainValidationException>(
            () => updated.Update("Gig", null, Start, Start.AddHours(1), null, Now));

        exception.Field.ShouldBe("endsAt");
        exception.Message.ShouldBe("End must be after the sales start of ticket type 'Early bird'.");
    }

    [Fact]
    public void Moving_the_end_after_a_start_only_sales_start_is_allowed()
    {
        var updated = Event.Create("Gig", null, Start, End, null, Now);
        updated.AddTicketType("Early bird", null, 15m, "EUR", 50, Start.AddHours(1), null, Now);

        updated.Update("Gig", null, Start, Start.AddHours(1).AddMinutes(1), null, Now);

        updated.EndsAt.ShouldBe(Start.AddHours(1).AddMinutes(1));
    }

    [Fact]
    public void The_feature_001_rules_are_checked_before_the_venue_and_sales_rules()
    {
        var updated = Event.Create("Gig", null, Start, End, null, Now);
        updated.AddTicketType("General admission", null, 25m, "EUR", 800, null, End, Now);

        var exception = Should.Throw<DomainValidationException>(
            () => updated.Update("Gig", null, Start, Start, NewVenue(capacity: 10), Now));

        exception.Field.ShouldBe("endsAt");
        exception.Message.ShouldBe("End must be after start.");
    }

    [Fact]
    public void The_venue_rule_is_checked_before_the_sales_rule()
    {
        var updated = Event.Create("Gig", null, Start, End, null, Now);
        updated.AddTicketType("General admission", null, 25m, "EUR", 800, null, End, Now);

        var exception = Should.Throw<DomainValidationException>(
            () => updated.Update("Gig", null, Start, End.AddHours(-1), NewVenue(capacity: 10), Now));

        exception.Field.ShouldBe("venueId");
    }

    private static Venue NewVenue(string name = "Riverside Hall", int capacity = 800) =>
        Venue.Create(name, "Main St 1", null, "Berlin", null, null, "DE", "Europe/Berlin", capacity);
}
