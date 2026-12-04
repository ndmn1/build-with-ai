using Acme.Ticketing.Api.Contracts.CheckIns;
using Acme.Ticketing.Application.CheckIns;

namespace Acme.Ticketing.Api.Mapping;

/// <summary>Request DTO → command mapping (API-08). Runs after validation: the event comes from the route and the rest is checked.</summary>
public static class CheckInsApiMapper
{
    public static ListCheckInsCommand ToCommand(this ListCheckInsRequest request, Guid eventId)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new ListCheckInsCommand(eventId, request.Cursor, request.PageSize, request.Gate, request.StaffId, request.From, request.To);
    }
}
