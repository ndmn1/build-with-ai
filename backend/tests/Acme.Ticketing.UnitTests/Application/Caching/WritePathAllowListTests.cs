using System.Reflection;
using Acme.Ticketing.Application.Events;
using Acme.Ticketing.Application.TicketTypes;
using Acme.Ticketing.Application.Venues;

namespace Acme.Ticketing.UnitTests.Application.Caching;

/// <summary>Research R108, FR-1106: the next class that writes venues, ticket types or events has to be added here on purpose.</summary>
public sealed class WritePathAllowListTests
{
    private static readonly HashSet<string> Allowed =
    [
        "VenueService",
        "EventService",
        "TicketTypeService",
        "OrderService",
        "OrderSettlement",
        "CheckInService",
        "CheckInQueryService",
        "ExpireOrdersJob",
        "SettlePaymentsJob",
        "PurgeIdempotencyJob",
    ];

    [Fact]
    public void Every_class_that_takes_a_catalog_repository_is_on_the_allow_list()
    {
        var repositories = new[] { typeof(IEventRepository), typeof(IVenueRepository), typeof(ITicketTypeRepository) };

        var takers = typeof(IEventRepository).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Where(t => t.GetConstructors(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic)
                .Any(c => c.GetParameters().Any(p => repositories.Contains(p.ParameterType))))
            .Select(t => t.Name)
            .Where(name => !Allowed.Contains(name))
            .ToList();

        takers.ShouldBeEmpty("a new class takes a catalog repository: does the new writer invalidate the cache? Add it to the allow-list only after answering that.");
    }

    [Fact]
    public void The_known_writers_are_found()
    {
        var names = typeof(IEventRepository).Assembly.GetTypes()
            .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IEventRepository))))
            .Select(t => t.Name);

        names.ShouldContain("EventService");
    }
}
