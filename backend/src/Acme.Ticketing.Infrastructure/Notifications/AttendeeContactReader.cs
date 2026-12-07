using Acme.Ticketing.Application.Notifications;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// The buyer of an order as the confirmation needs them, read when sending (research R121, R123) so an erased or deleted order is
/// honored. No order stores a phone number today, so <see cref="AttendeeContact.Phone"/> is always <see langword="null"/>. The
/// order is read through the tenant and soft-delete filters of the current scope.
/// </summary>
public sealed class AttendeeContactReader(TicketingDbContext dbContext) : IAttendeeContactReader
{
    public async Task<AttendeeContact?> GetAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var email = await dbContext.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.BuyerEmail })
            .FirstOrDefaultAsync(cancellationToken);
        if (email is null)
        {
            return null;
        }

        return new AttendeeContact(string.IsNullOrWhiteSpace(email.BuyerEmail) ? null : email.BuyerEmail, null);
    }
}
