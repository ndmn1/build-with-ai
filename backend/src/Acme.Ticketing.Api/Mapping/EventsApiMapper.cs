using Acme.Ticketing.Api.Contracts.Events;
using Acme.Ticketing.Application.Events;
using Riok.Mapperly.Abstractions;

namespace Acme.Ticketing.Api.Mapping;

/// <summary>
/// Request DTO → command/query mapping (API-08). Runs after validation, so required values are present.
/// </summary>
[Mapper(ThrowOnMappingNullMismatch = true)]
public static partial class EventsApiMapper
{
    public static partial CreateEventCommand ToCommand(this CreateEventRequest request);
}
