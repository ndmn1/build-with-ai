using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Domain.Orders;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>Data-model.md <c>CachedTicketType</c>: a new response property must be carried by the cached shape or declared live.</summary>
public sealed class CachedTicketTypeMapperTests
{
    private static readonly string[] LiveFigures = [nameof(TicketTypeResponse.TicketsSold), nameof(TicketTypeResponse.TicketsHeld), nameof(TicketTypeResponse.TicketsAvailable)];

    private static readonly DateTimeOffset Moment = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_cached_shape_carries_every_response_property_except_the_declared_live_figures()
    {
        var response = typeof(TicketTypeResponse).GetProperties().Select(p => p.Name).Except(LiveFigures).Order();
        var cached = typeof(CachedTicketType).GetProperties().Select(p => p.Name).Order();

        cached.ShouldBe(response);
    }

    [Fact]
    public void A_response_survives_the_round_trip_with_fresh_counts()
    {
        var id = Guid.NewGuid();
        var response = new TicketTypeResponse(id, Guid.NewGuid(), "VIP", "d", 60m, "EUR", 30, Moment, Moment.AddDays(1), 3, Moment, "a", Moment, "b");

        var back = response.ToCached().ToResponse(new TicketCounts(new Dictionary<Guid, (int Sold, int Held)> { [id] = (10, 5) }));

        back.ShouldBe(response with { TicketsSold = 10, TicketsHeld = 5, TicketsAvailable = 15 });
    }
}
