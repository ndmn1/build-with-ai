using Acme.Ticketing.Application.Common;
using Acme.Ticketing.Domain.Events;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Events;

public sealed class EventServiceDeleteTests : EventServiceTestBase
{
    [Fact]
    public async Task Delete_of_a_missing_event_throws_not_found_and_does_not_save()
    {
        var id = Guid.CreateVersion7();
        Repository.GetByIdAsync(id, Token).Returns((Event?)null);

        await Should.ThrowAsync<NotFoundException>(() => Service.DeleteAsync(id, Token));

        Repository.DidNotReceiveWithAnyArgs().Remove(default!);
        await UnitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Delete_removes_the_event_then_saves_once()
    {
        var existing = NewEvent();
        Repository.GetByIdAsync(existing.Id, Token).Returns(existing);

        await Service.DeleteAsync(existing.Id, Token);

        Received.InOrder(() =>
        {
            Repository.Remove(existing);
            UnitOfWork.SaveChangesAsync(Token);
        });
        await UnitOfWork.Received(1).SaveChangesAsync(Token);
    }
}
