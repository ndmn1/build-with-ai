using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Events;

public sealed class EventServiceCreateGetTests : EventServiceTestBase
{
    [Fact]
    public async Task Create_adds_the_event_saves_once_and_returns_the_response()
    {
        var start = Now.AddDays(10);
        var command = new CreateEventCommand("  Spring Jazz Night ", "Live jazz", start, start.AddHours(2));

        var response = await Service.CreateAsync(command, Token);

        Repository.Received(1).Add(Arg.Is<Event>(e => e.Title == "Spring Jazz Night" && e.StartsAt == start));
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
        response.Title.ShouldBe("Spring Jazz Night");
        response.Description.ShouldBe("Live jazz");
        response.StartsAt.ShouldBe(start);
        response.EndsAt.ShouldBe(start.AddHours(2));
        response.Id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Create_uses_the_clock_for_the_start_rule()
    {
        var command = new CreateEventCommand("Title", null, Now.AddMinutes(-1), Now.AddHours(1));

        var exception = await Should.ThrowAsync<DomainValidationException>(() => Service.CreateAsync(command, Token));

        exception.Field.ShouldBe("startsAt");
        Repository.DidNotReceiveWithAnyArgs().Add(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Get_returns_the_mapped_event()
    {
        var existing = NewEvent();
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);

        var response = await Service.GetAsync(existing.Id, Token);

        response.Id.ShouldBe(existing.Id);
        response.Title.ShouldBe(existing.Title);
        response.Description.ShouldBe(existing.Description);
        response.StartsAt.ShouldBe(existing.StartsAt);
        response.EndsAt.ShouldBe(existing.EndsAt);
        response.Version.ShouldBe(existing.Version);
        response.CreatedBy.ShouldBe(existing.CreatedBy);
    }

    [Fact]
    public async Task Get_of_a_missing_event_throws_not_found()
    {
        var id = Guid.CreateVersion7();
        Repository.GetByIdAsync(id, Token).Returns((Event?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.GetAsync(id, Token));
    }
}
