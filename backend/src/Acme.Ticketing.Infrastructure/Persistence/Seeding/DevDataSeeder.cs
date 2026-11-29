using Acme.Ticketing.Domain.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Acme.Ticketing.Infrastructure.Persistence.Seeding;

/// <summary>
/// Sample events for local development and tests (DAT-06, FR-017). IDs are fixed and only missing IDs
/// are inserted, so running it again changes nothing. Does nothing outside Development and Testing.
/// </summary>
public sealed partial class DevDataSeeder(
    TicketingDbContext dbContext,
    IHostEnvironment environment,
    TimeProvider clock,
    ILogger<DevDataSeeder> logger)
{
    public const string TestingEnvironment = "Testing";

    private static readonly (Guid Id, string Title, string Description, int DaysFromToday, int StartHourUtc, int Hours)[] Samples =
    [
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000001"), "Spring Jazz Night", "An evening of live jazz.", 14, 12, 3),
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000002"), "Indie Rock Showcase", "Four local bands on one stage.", 21, 13, 4),
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000003"), "Chamber Music Matinee", "String quartets by candlelight.", 28, 7, 2),
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000004"), "Tech Meetup: Cloud Native", "Talks and networking.", 35, 11, 3),
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000005"), "Stand-up Comedy Night", "Five comedians, one mic.", 42, 13, 2),
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000006"), "Food Truck Festival", "Street food from 20 vendors.", 49, 3, 8),
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000007"), "Photography Workshop", "Hands-on street photography.", 56, 2, 4),
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000008"), "Electronic Music Festival", "Two stages, all night.", 63, 14, 8),
        (Guid.Parse("0193f1d2-5eed-7000-8000-000000000009"), "Startup Pitch Day", "Ten startups, one jury.", 70, 2, 6),
        (Guid.Parse("0193f1d2-5eed-7000-8000-00000000000a"), "Classical Gala Concert", "Symphony orchestra season finale.", 77, 12, 3),
    ];

    public static IReadOnlyList<Guid> SeedEventIds { get; } = [.. Samples.Select(s => s.Id)];

    public static bool IsEnabledFor(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || environment.IsEnvironment(TestingEnvironment);
    }

    /// <summary>Inserts the sample events that are missing and returns how many were inserted.</summary>
    public async Task<int> SeedAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabledFor(environment))
        {
            return 0;
        }

        // IDs are unique across all organizers, so look past both filters.
        var existing = await dbContext.Set<Event>()
            .IgnoreQueryFilters()
            .Where(e => SeedEventIds.Contains(e.Id))
            .Select(e => e.Id)
            .ToListAsync(cancellationToken);

        var now = clock.GetUtcNow();
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var missing = Samples.Where(s => !existing.Contains(s.Id)).ToList();
        foreach (var sample in missing)
        {
            var startsAt = today.AddDays(sample.DaysFromToday).AddHours(sample.StartHourUtc);
            var sampleEvent = Event.Create(sample.Title, sample.Description, startsAt, startsAt.AddHours(sample.Hours), now);
            dbContext.Entry(sampleEvent).Property(e => e.Id).CurrentValue = sample.Id;
            dbContext.Add(sampleEvent);
        }

        if (missing.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            LogSeeded(logger, missing.Count, environment.EnvironmentName);
        }

        return missing.Count;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} sample events in {Environment}")]
    private static partial void LogSeeded(ILogger logger, int count, string environment);
}
