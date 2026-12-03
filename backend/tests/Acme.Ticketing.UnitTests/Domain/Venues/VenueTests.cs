using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Venues;

namespace Acme.Ticketing.UnitTests.Domain.Venues;

/// <summary>data-model.md "Venue" field rules and domain behaviour.</summary>
public sealed class VenueTests
{
    [Fact]
    public void Create_sets_every_field()
    {
        var venue = Venue.Create("Riverside Hall", "Uferstraße 12", "Hof 2", "Berlin", "Berlin", "10115", "DE", "Europe/Berlin", 800);

        venue.Name.ShouldBe("Riverside Hall");
        venue.AddressLine1.ShouldBe("Uferstraße 12");
        venue.AddressLine2.ShouldBe("Hof 2");
        venue.City.ShouldBe("Berlin");
        venue.Region.ShouldBe("Berlin");
        venue.PostalCode.ShouldBe("10115");
        venue.Country.ShouldBe("DE");
        venue.TimeZone.ShouldBe("Europe/Berlin");
        venue.Capacity.ShouldBe(800);
        venue.Id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void Create_trims_text_and_upper_cases_the_country()
    {
        var venue = Venue.Create("  Main Hall ", " Main St 1 ", " Floor 2 ", " Berlin ", " BE ", " 10115 ", " de ", " Europe/Berlin ", 10);

        venue.Name.ShouldBe("Main Hall");
        venue.AddressLine1.ShouldBe("Main St 1");
        venue.AddressLine2.ShouldBe("Floor 2");
        venue.City.ShouldBe("Berlin");
        venue.Region.ShouldBe("BE");
        venue.PostalCode.ShouldBe("10115");
        venue.Country.ShouldBe("DE");
        venue.TimeZone.ShouldBe("Europe/Berlin");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_optional_fields_become_null(string? blank)
    {
        var venue = Venue.Create("Hall", "Main St 1", blank, "Berlin", blank, blank, "DE", "Europe/Berlin", 10);

        venue.AddressLine2.ShouldBeNull();
        venue.Region.ShouldBeNull();
        venue.PostalCode.ShouldBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Name_is_required(string? name)
    {
        ShouldFail(() => Create(name: name!), "name", "Name is required.");
    }

    [Fact]
    public void Name_of_200_characters_is_allowed_and_201_is_refused()
    {
        Create(name: new string('n', 200)).Name.Length.ShouldBe(200);
        ShouldFail(() => Create(name: new string('n', 201)), "name", "Name must be at most 200 characters.");
    }

    [Fact]
    public void Address_line_1_is_required_and_at_most_200()
    {
        ShouldFail(() => Create(addressLine1: " "), "addressLine1", "Address line 1 is required.");
        Create(addressLine1: new string('a', 200)).AddressLine1.Length.ShouldBe(200);
        ShouldFail(() => Create(addressLine1: new string('a', 201)), "addressLine1", "Address line 1 must be at most 200 characters.");
    }

    [Fact]
    public void Address_line_2_is_at_most_200()
    {
        Create(addressLine2: new string('a', 200)).AddressLine2!.Length.ShouldBe(200);
        ShouldFail(() => Create(addressLine2: new string('a', 201)), "addressLine2", "Address line 2 must be at most 200 characters.");
    }

    [Fact]
    public void City_is_required_and_at_most_100()
    {
        ShouldFail(() => Create(city: ""), "city", "City is required.");
        Create(city: new string('c', 100)).City.Length.ShouldBe(100);
        ShouldFail(() => Create(city: new string('c', 101)), "city", "City must be at most 100 characters.");
    }

    [Fact]
    public void Region_is_at_most_100()
    {
        Create(region: new string('r', 100)).Region!.Length.ShouldBe(100);
        ShouldFail(() => Create(region: new string('r', 101)), "region", "Region must be at most 100 characters.");
    }

    [Fact]
    public void Postal_code_is_at_most_20()
    {
        Create(postalCode: new string('1', 20)).PostalCode!.Length.ShouldBe(20);
        ShouldFail(() => Create(postalCode: new string('1', 21)), "postalCode", "Postal code must be at most 20 characters.");
    }

    [Theory]
    [InlineData("XX")]
    [InlineData("DEU")]
    [InlineData("")]
    public void Country_must_be_an_assigned_code(string country)
    {
        ShouldFail(() => Create(country: country), "country", Venue.CountryMessage);
    }

    [Fact]
    public void Time_zone_is_required_and_at_most_64()
    {
        ShouldFail(() => Create(timeZone: " "), "timeZone", "Time zone is required.");
        Create(timeZone: new string('t', 64)).TimeZone.Length.ShouldBe(64);
        ShouldFail(() => Create(timeZone: new string('t', 65)), "timeZone", "Time zone must be at most 64 characters.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1_000_001)]
    public void Capacity_out_of_range_is_refused(int capacity)
    {
        ShouldFail(() => Create(capacity: capacity), "capacity", Venue.CapacityMessage);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1_000_000)]
    public void Capacity_bounds_are_allowed(int capacity)
    {
        Create(capacity: capacity).Capacity.ShouldBe(capacity);
    }

    [Fact]
    public void Update_replaces_every_field()
    {
        var venue = Create();

        venue.Update(" New Hall ", "New St 2", "Back", "Hamburg", "HH", "20457", "de", "Europe/Berlin", 900, eventsOverNewCapacity: 0);

        venue.Name.ShouldBe("New Hall");
        venue.AddressLine1.ShouldBe("New St 2");
        venue.AddressLine2.ShouldBe("Back");
        venue.City.ShouldBe("Hamburg");
        venue.Region.ShouldBe("HH");
        venue.PostalCode.ShouldBe("20457");
        venue.Country.ShouldBe("DE");
        venue.Capacity.ShouldBe(900);
    }

    [Fact]
    public void Lowering_the_capacity_below_an_events_tickets_is_refused_and_changes_nothing()
    {
        var venue = Create(capacity: 500);

        var exception = Should.Throw<DomainValidationException>(() => Update(venue, "Renamed", capacity: 300, eventsOverNewCapacity: 2));

        exception.Field.ShouldBe("capacity");
        exception.Message.ShouldBe("2 event(s) at this venue offer more tickets than the new capacity.");
        venue.Capacity.ShouldBe(500);
        venue.Name.ShouldBe("Hall");
    }

    [Fact]
    public void Lowering_the_capacity_with_no_event_over_it_is_allowed()
    {
        var venue = Create(capacity: 500);

        Update(venue, capacity: 300, eventsOverNewCapacity: 0);

        venue.Capacity.ShouldBe(300);
    }

    [Fact]
    public void Raising_or_keeping_the_capacity_ignores_the_count()
    {
        var venue = Create(capacity: 500);

        Update(venue, capacity: 500, eventsOverNewCapacity: 3);
        venue.Capacity.ShouldBe(500);

        Update(venue, capacity: 700, eventsOverNewCapacity: 3);
        venue.Capacity.ShouldBe(700);
    }

    [Fact]
    public void Update_checks_the_field_rules_and_changes_nothing_on_failure()
    {
        var venue = Create();

        var exception = Should.Throw<DomainValidationException>(() => Update(venue, name: " "));

        exception.Field.ShouldBe("name");
        venue.Name.ShouldBe("Hall");
    }

    [Fact]
    public void Audit_item_type_is_venue()
    {
        ((IAuditable)Create()).AuditItemType.ShouldBe("venue");
        Venue.ItemType.ShouldBe("venue");
    }

    private static Venue Create(
        string name = "Hall",
        string addressLine1 = "Main St 1",
        string? addressLine2 = null,
        string city = "Berlin",
        string? region = null,
        string? postalCode = null,
        string country = "DE",
        string timeZone = "Europe/Berlin",
        int capacity = 500) =>
        Venue.Create(name, addressLine1, addressLine2, city, region, postalCode, country, timeZone, capacity);

    private static void Update(Venue venue, string name = "Hall", int capacity = 500, int eventsOverNewCapacity = 0) =>
        venue.Update(name, "Main St 1", null, "Berlin", null, null, "DE", "Europe/Berlin", capacity, eventsOverNewCapacity);

    private static void ShouldFail(Action action, string field, string message)
    {
        var exception = Should.Throw<DomainValidationException>(action);
        exception.Field.ShouldBe(field);
        exception.Message.ShouldBe(message);
    }
}
