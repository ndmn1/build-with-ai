using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Domain.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Events;

public sealed class EventServiceUpdateTests : EventServiceTestBase
{
    [Fact]
    public async Task Update_of_a_missing_event_throws_not_found()
    {
        var id = Guid.CreateVersion7();
        Repository.GetByIdAsync(id, Token).Returns((Event?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.UpdateAsync(Command(id, version: 1), Token));

        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_stale_version_throws_conflict_with_the_contract_detail_and_does_not_save()
    {
        var existing = NewEvent();
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);

        var conflict = await Should.ThrowAsync<ConflictException>(
            () => Service.UpdateAsync(Command(existing.Id, version: existing.Version + 1), Token));

        conflict.Message.ShouldBe("The event was changed by someone else. Fetch it again and retry.");
        existing.Title.ShouldBe("Spring Jazz Night");
        Repository.DidNotReceiveWithAnyArgs().SetOriginalVersion(default!, default);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_matching_version_updates_sets_the_original_version_and_saves_once()
    {
        var existing = NewEvent();
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);
        var command = Command(existing.Id, version: existing.Version) with { Title = "Updated title" };

        var response = await Service.UpdateAsync(command, Token);

        existing.Title.ShouldBe("Updated title");
        Repository.Received(1).SetOriginalVersion(existing, command.Version);
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
        response.Title.ShouldBe("Updated title");
        response.Id.ShouldBe(existing.Id);
    }

    [Fact]
    public async Task An_update_with_unchanged_values_still_marks_the_event_modified_before_saving()
    {
        var existing = NewEvent();
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);
        var command = new UpdateEventCommand(
            existing.Id, existing.Title, existing.Description, existing.StartsAt, existing.EndsAt, existing.Version);

        await Service.UpdateAsync(command, Token);

        Received.InOrder(() =>
        {
            Repository.Update(existing);
            Repository.SetOriginalVersion(existing, command.Version);
            UnitOfWork.SaveChangesAsync(Token);
        });
    }

    private static UpdateEventCommand Command(Guid id, long version) =>
        new(id, "Spring Jazz Night", null, Now.AddDays(40), Now.AddDays(40).AddHours(2), version);
}
