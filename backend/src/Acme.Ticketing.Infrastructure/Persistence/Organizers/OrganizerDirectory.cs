using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Organizers;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence.Organizers;

/// <summary>A primary-key read of <c>organizers</c>, untracked and uncached (research R27, R28).</summary>
public sealed class OrganizerDirectory(TicketingDbContext dbContext) : IOrganizerDirectory
{
    public Task<bool> IsActiveAsync(Guid organizerId, CancellationToken cancellationToken) =>
        dbContext.Organizers
            .AsNoTracking()
            .AnyAsync(o => o.Id == organizerId && o.Status == OrganizerStatus.Active, cancellationToken);
}
