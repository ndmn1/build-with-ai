using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Venues;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Venues;

public sealed class VenueServiceCreateGetTests : VenueServiceTestBase
{
    [Fact]
    public async Task Create_resolves_the_time_zone_adds_the_venue_saves_once_and_returns_it()
    {
        var response = await Service.CreateAsync(CreateCommand(name: "  Riverside Hall "), Token);

        Venues.Received(1).Add(Arg.Is<Venue>(v => v.Name == "Riverside Hall" && v.TimeZone == "Europe/Berlin" && v.Country == "DE"));
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
        response.Name.ShouldBe("Riverside Hall");
        response.TimeZone.ShouldBe("Europe/Berlin");
        response.Country.ShouldBe("DE");
        response.PostalCode.ShouldBe("10115");
        response.Capacity.ShouldBe(500);
        response.Id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Create_checks_the_trimmed_name_against_other_venues()
    {
        await Service.CreateAsync(CreateCommand(name: " Main Hall "), Token);

        await Venues.Received(1).NameExistsAsync("Main Hall", null, Token);
    }

    [Fact]
    public async Task Create_with_an_unknown_time_zone_throws_a_time_zone_error_and_does_not_save()
    {
        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.CreateAsync(CreateCommand(timeZone: "Mars/Base"), Token));

        exception.Field.ShouldBe("timeZone");
        exception.Message.ShouldBe(Venue.TimeZoneMessage);
        Venues.DidNotReceiveWithAnyArgs().Add(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Create_with_an_invalid_field_throws_before_the_name_check()
    {
        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.CreateAsync(CreateCommand(capacity: 0), Token));

        exception.Field.ShouldBe("capacity");
        await Venues.DidNotReceiveWithAnyArgs().NameExistsAsync(default!, default, default);
    }

    [Fact]
    public async Task Create_with_a_name_already_used_throws_conflict_and_does_not_save()
    {
        Venues.NameExistsAsync("Riverside Hall", null, Token).Returns(true);

        var conflict = await Should.ThrowAsync<ConflictException>(() => Service.CreateAsync(CreateCommand(), Token));

        conflict.Message.ShouldBe("A venue with this name already exists.");
        Venues.DidNotReceiveWithAnyArgs().Add(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Get_returns_the_mapped_venue()
    {
        var existing = NewVenue();
        Venues.GetByIdAsync(existing.Id, Token).Returns(existing);

        var response = await Service.GetAsync(existing.Id, Token);

        response.Id.ShouldBe(existing.Id);
        response.Name.ShouldBe(existing.Name);
        response.AddressLine1.ShouldBe(existing.AddressLine1);
        response.City.ShouldBe(existing.City);
        response.Capacity.ShouldBe(existing.Capacity);
        response.Version.ShouldBe(existing.Version);
    }

    [Fact]
    public async Task Get_of_a_missing_venue_throws_not_found()
    {
        var id = Guid.CreateVersion7();
        Venues.GetByIdAsync(id, Token).Returns((Venue?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.GetAsync(id, Token));
    }
}
