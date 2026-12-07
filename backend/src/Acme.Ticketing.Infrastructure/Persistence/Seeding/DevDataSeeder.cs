using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Caching;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Events;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Domain.TicketTypes;
using Acme.Ticketing.Domain.Venues;
using Acme.Ticketing.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Persistence.Seeding;

/// <summary>
/// Sample organizers, venues, events and ticket types for local development and tests (DAT-06, FR-017, FR-226;
/// data-model.md "Organizer" seed rows and "Seed data"). IDs are fixed and only missing rows are inserted, so running
/// it again changes nothing. Does nothing outside Development and Testing. Tenant-owned rows are written in their own
/// scope for their organizer, the pattern every non-request job follows (plan.md "Non-request work", SEC-06), and
/// always through the domain (<c>A03</c>).
/// </summary>
public sealed partial class DevDataSeeder(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    TimeProvider clock,
    ILogger<DevDataSeeder> logger)
{
    public const string TestingEnvironment = "Testing";

    public static readonly Guid DefaultOrganizerId = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");

    public static readonly Guid SecondOrganizerId = Guid.Parse("0193f1d2-0000-7000-8000-000000000002");

    public static readonly Guid SuspendedOrganizerId = Guid.Parse("0193f1d2-0000-7000-8000-000000000003");

    public static readonly Guid RiversideHallId = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01");

    public static readonly Guid BlueNoteClubId = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e02");

    public static readonly Guid CityParkGroundsId = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e03");

    public static readonly Guid HarbourPavilionId = Guid.Parse("0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e04");

    private static readonly (Guid Id, string Name, bool Suspended)[] OrganizerSamples =
    [
        (DefaultOrganizerId, "Default organizer", false),
        (SecondOrganizerId, "Second demo organizer", false),
        (SuspendedOrganizerId, "Suspended demo organizer", true),
    ];

    private static readonly VenueSample[] VenueSamples =
    [
        new(RiversideHallId, DefaultOrganizerId, "Riverside Hall", "Uferstraße 12", "Berlin", "10115", "DE", "Europe/Berlin", 800),
        new(BlueNoteClubId, DefaultOrganizerId, "Blue Note Club", "Keizersgracht 120", "Amsterdam", "1015 CX", "NL", "Europe/Amsterdam", 150),
        new(CityParkGroundsId, DefaultOrganizerId, "City Park Grounds", "Parkallee 1", "Berlin", "10557", "DE", "Europe/Berlin", 5000),
        new(HarbourPavilionId, SecondOrganizerId, "Harbour Pavilion", "Am Kaiserkai 5", "Hamburg", "20457", "DE", "Europe/Berlin", 400),
    ];

    private static readonly EventSample[] Samples =
    [
        new(1, "Spring Jazz Night", "An evening of live jazz.", 14, 12, 3, BlueNoteClubId, [("General admission", 25, 100), ("VIP", 60, 30)]),
        new(2, "Indie Rock Showcase", "Four local bands on one stage.", 21, 13, 4, RiversideHallId, [("General admission", 30, 600), ("VIP", 75, 100)]),
        new(3, "Chamber Music Matinee", "String quartets by candlelight.", 28, 7, 2, BlueNoteClubId, [("General admission", 20, 100), ("VIP", 45, 40)]),
        new(4, "Tech Meetup: Cloud Native", "Talks and networking.", 35, 11, 3, RiversideHallId, [("General admission", 10, 300), ("VIP", 40, 50)]),
        new(5, "Stand-up Comedy Night", "Five comedians, one mic.", 42, 13, 2, BlueNoteClubId, [("General admission", 18, 120), ("VIP", 35, 20)]),
        new(6, "Food Truck Festival", "Street food from 20 vendors.", 49, 3, 8, CityParkGroundsId, [("General admission", 12, 3000), ("VIP", 50, 300), ("Weekend pass", 30, 1000)]),
        new(7, "Photography Workshop", "Hands-on street photography.", 56, 2, 4, RiversideHallId, [("General admission", 85, 40), ("VIP", 150, 10)]),
        new(8, "Electronic Music Festival", "Two stages, all night.", 63, 14, 8, CityParkGroundsId, [("General admission", 55, 3500), ("VIP", 120, 400), ("Weekend pass", 95, 800)]),
        new(9, "Startup Pitch Day", "Ten startups, one jury.", 70, 2, 6, RiversideHallId, [("General admission", 15, 400), ("VIP", 45, 60)]),
        new(10, "Classical Gala Concert", "Symphony orchestra season finale.", 77, 12, 3, RiversideHallId, [("General admission", 45, 600), ("VIP", 110, 150)]),
    ];

    private const string SampleCurrency = "EUR";

    public static IReadOnlyList<Guid> SeedEventIds { get; } = [.. Samples.Select(s => s.Id)];

    public static IReadOnlyList<Guid> SeedVenueIds { get; } = [.. VenueSamples.Select(v => v.Id)];

    /// <summary>The fixed ID of sample ticket type <paramref name="index"/> (0-based) of sample event <paramref name="eventId"/>.</summary>
    public static Guid SeedTicketTypeId(Guid eventId, int index) =>
        Guid.Parse($"0193f1d2-7e7e-7000-8000-{Array.FindIndex(Samples, s => s.Id == eventId) + 1:D10}{index + 1:D2}");

    /// <summary>Every sample ticket type ID with its event, for tests.</summary>
    public static IReadOnlyList<(Guid EventId, Guid TicketTypeId)> SeedTicketTypeIds { get; } =
        [.. Samples.SelectMany(s => s.TicketTypes.Select((_, i) => (s.Id, SeedTicketTypeId(s.Id, i))))];

    public static bool IsEnabledFor(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || environment.IsEnvironment(TestingEnvironment);
    }

    /// <summary>Inserts the sample rows that are missing and returns how many events were inserted.</summary>
    public async Task<int> SeedAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabledFor(environment))
        {
            return 0;
        }

        await SeedOrganizersAsync(cancellationToken);
        foreach (var organizerId in VenueSamples.Select(v => v.OrganizerId).Distinct())
        {
            await SeedVenuesAsync(organizerId, cancellationToken);
        }

        var inserted = await SeedEventsAsync(cancellationToken);
        await SeedEventVenuesAndTicketTypesAsync(cancellationToken);
        await SeedOrdersAsync(cancellationToken);
        await SeedCheckInsAsync(cancellationToken);
        await SeedNotificationsAsync(cancellationToken);
        await InvalidateCacheAsync();
        return inserted;
    }

    /// <summary>
    /// Replaces the venue, event and ticket type scopes of each seeded organizer, so a cache that outlived a restart cannot show answers from
    /// before the seed (feature 011 research R108). A failure is handled by the invalidator and never stops the seeder.
    /// </summary>
    private async Task InvalidateCacheAsync()
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        if (!scope.ServiceProvider.GetRequiredService<IOptions<CacheOptions>>().Value.Enabled)
        {
            return;
        }

        var invalidator = scope.ServiceProvider.GetRequiredService<CacheInvalidator>();
        foreach (var organizerId in VenueSamples.Select(v => v.OrganizerId).Append(DefaultOrganizerId).Distinct())
        {
            await invalidator.InvalidateAsync(CacheInvalidator.ScopesForSeeder(organizerId, organizerId == DefaultOrganizerId ? SeedEventIds : []));
        }
    }

    private async Task SeedOrganizersAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        var ids = OrganizerSamples.Select(o => o.Id).ToList();
        var existing = await dbContext.Organizers.Where(o => ids.Contains(o.Id)).Select(o => o.Id).ToListAsync(cancellationToken);
        var missing = OrganizerSamples.Where(o => !existing.Contains(o.Id)).ToList();
        foreach (var sample in missing)
        {
            var organizer = Organizer.Create(sample.Id, sample.Name);
            if (sample.Suspended)
            {
                organizer.Suspend();
            }

            dbContext.Add(organizer);
        }

        if (missing.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            LogSeededOrganizers(logger, missing.Count, environment.EnvironmentName);
        }
    }

    private async Task SeedVenuesAsync(Guid organizerId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(organizerId);
        var dbContext = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        // IDs are unique across all organizers, so look past the tenant filter.
        var existing = await dbContext.Venues
            .IgnoreQueryFilters()
            .Where(v => SeedVenueIds.Contains(v.Id))
            .Select(v => v.Id)
            .ToListAsync(cancellationToken);

        // A venue of this organizer with a sample's name (any case) counts as present: names are unique per organizer.
        var sampleNames = VenueSamples.Select(v => v.Name.ToLowerInvariant()).ToList();
        var takenNames = await dbContext.Venues
            .Select(v => EF.Property<string>(v, VenueConfiguration.NormalizedName))
            .Where(name => sampleNames.Contains(name))
            .ToListAsync(cancellationToken);

        var missing = VenueSamples
            .Where(v => v.OrganizerId == organizerId && !existing.Contains(v.Id) && !takenNames.Contains(v.Name.ToLowerInvariant()))
            .ToList();
        foreach (var sample in missing)
        {
            var venue = Venue.Create(sample.Name, sample.AddressLine1, null, sample.City, null, sample.PostalCode, sample.Country, sample.TimeZone, sample.Capacity);
            dbContext.Entry(venue).Property(v => v.Id).CurrentValue = sample.Id;
            dbContext.Add(venue);
        }

        if (missing.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            LogSeededVenues(logger, missing.Count, environment.EnvironmentName);
        }
    }

    private async Task<int> SeedEventsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(DefaultOrganizerId);
        var dbContext = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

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
            var sampleEvent = Event.Create(sample.Title, sample.Description, startsAt, startsAt.AddHours(sample.Hours), venue: null, now);
            dbContext.Entry(sampleEvent).Property(e => e.Id).CurrentValue = sample.Id;
            dbContext.Add(sampleEvent);
        }

        if (missing.Count > 0)
        {
            DiscardDomainEvents(dbContext);
            await dbContext.SaveChangesAsync(cancellationToken);
            LogSeeded(logger, missing.Count, environment.EnvironmentName);
        }

        return missing.Count;
    }

    /// <summary>
    /// Gives each sample event of the default organizer its venue if it has none (keeping every other field), and adds
    /// its missing sample ticket types if it has not ended: an ended event is read-only (FR-219). A sample event someone
    /// changed so that a sample no longer fits (another venue or currency, a clashing name) is left as it is.
    /// </summary>
    private async Task SeedEventVenuesAndTicketTypesAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(DefaultOrganizerId);
        var dbContext = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        // Fixed ticket type IDs are set after the aggregate creates them, before change tracking sees them.
        dbContext.ChangeTracker.AutoDetectChangesEnabled = false;

        var venues = await dbContext.Venues.Where(v => SeedVenueIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, cancellationToken);
        var events = await dbContext.Set<Event>()
            .Include(e => e.Venue)
            .Include(e => e.TicketTypes)
            .Where(e => SeedEventIds.Contains(e.Id))
            .ToListAsync(cancellationToken);
        var seedTicketTypeIds = SeedTicketTypeIds.Select(t => t.TicketTypeId).ToList();
        var existingTicketTypes = await dbContext.TicketTypes
            .IgnoreQueryFilters()
            .Where(t => seedTicketTypeIds.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);

        var now = clock.GetUtcNow();
        var venuesSet = 0;
        var ticketTypesAdded = 0;
        foreach (var sampleEvent in events)
        {
            var sample = Array.Find(Samples, s => s.Id == sampleEvent.Id)!;
            if (sampleEvent.VenueId is null && venues.TryGetValue(sample.VenueId, out var venue) && sampleEvent.TicketsOffered <= venue.Capacity)
            {
                sampleEvent.Update(sampleEvent.Title, sampleEvent.Description, sampleEvent.StartsAt, sampleEvent.EndsAt, venue, now);
                venuesSet++;
            }

            if (sampleEvent.EndsAt <= Entity.UtcMicroseconds(now))
            {
                continue;
            }

            for (var index = 0; index < sample.TicketTypes.Length; index++)
            {
                var id = SeedTicketTypeId(sample.Id, index);
                if (existingTicketTypes.Contains(id))
                {
                    continue;
                }

                var (name, price, quantity) = sample.TicketTypes[index];
                if (TryAddTicketType(sampleEvent, name, price, quantity, now) is { } added)
                {
                    dbContext.Entry(added).Property(t => t.Id).CurrentValue = id;
                    ticketTypesAdded++;
                }
            }
        }

        dbContext.ChangeTracker.DetectChanges();
        if (venuesSet + ticketTypesAdded > 0)
        {
            DiscardDomainEvents(dbContext);
            await dbContext.SaveChangesAsync(cancellationToken);
            LogSeededTicketTypes(logger, venuesSet, ticketTypesAdded, environment.EnvironmentName);
        }
    }

    /// <summary>
    /// Feature 004 (FR-329, data-model.md "Sample data"): for each sample event that has not ended and has ticket types, one
    /// order in each stored status for the sample attendees, plus a 0-total paid order when a free ticket type exists. Orders
    /// are built through <see cref="Order.Place"/> and the order's own methods (<c>A03</c>) and are idempotent by their request
    /// key <c>seed-&lt;event&gt;-&lt;status&gt;</c> per attendee, looked up without the retention window, so a re-run adds nothing.
    /// An order that no longer fits (its event ended or was deleted, or its ticket type lacks tickets) is skipped.
    /// </summary>
    private async Task SeedOrdersAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(DefaultOrganizerId);
        var dbContext = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        var codes = scope.ServiceProvider.GetRequiredService<ITicketCodeGenerator>();

        var now = clock.GetUtcNow();
        var events = await dbContext.Set<Event>()
            .Include(e => e.TicketTypes)
            .Where(e => SeedEventIds.Contains(e.Id) && e.EndsAt > now)
            .ToListAsync(cancellationToken);
        var existingKeys = await dbContext.Orders
            .Where(o => o.RequestKey.StartsWith("seed-"))
            .Select(o => o.AttendeeId + "|" + o.RequestKey)
            .ToListAsync(cancellationToken);

        var added = 0;
        var committed = new Dictionary<Guid, int>();
        foreach (var sampleEvent in events)
        {
            var type = sampleEvent.TicketTypes.OrderBy(t => t.Price).ThenBy(t => t.Name, StringComparer.Ordinal).LastOrDefault(t => t.Price > 0);
            if (type is not null)
            {
                foreach (var (status, attendee) in new[]
                {
                    ("awaiting", FirstAttendee), ("paid", FirstAttendee), ("cancelled", SecondAttendee), ("expired", SecondAttendee), ("refunded", FirstAttendee),
                })
                {
                    var key = $"seed-{sampleEvent.Id:N}-{status}";
                    // Seeded orders skip the capacity check, so keep what they hold within the ticket type's quantity.
                    var holds = status is "awaiting" or "paid" ? 2 : 0;
                    if (committed.GetValueOrDefault(type.Id) + holds > type.Quantity)
                    {
                        continue;
                    }

                    if (!existingKeys.Contains($"{attendee}|{key}") && TryBuildSampleOrder(sampleEvent, type, attendee, key, status, now, codes) is { } order)
                    {
                        dbContext.Add(order);
                        committed[type.Id] = committed.GetValueOrDefault(type.Id) + holds;
                        added++;
                    }
                }
            }

            var free = sampleEvent.TicketTypes.FirstOrDefault(t => t.Price == 0);
            var freeKey = $"seed-{sampleEvent.Id:N}-free";
            if (free is not null && free.Quantity >= 2 && !existingKeys.Contains($"{FirstAttendee}|{freeKey}")
                && TryBuildSampleOrder(sampleEvent, free, FirstAttendee, freeKey, "paid", now, codes) is { } freeOrder)
            {
                dbContext.Add(freeOrder);
                added++;
            }
        }

        if (added > 0)
        {
            DiscardDomainEvents(dbContext);
            await dbContext.SaveChangesAsync(cancellationToken);
            LogSeededOrders(logger, added, environment.EnvironmentName);
        }
    }

    /// <summary>
    /// Sample check-ins (feature 006, FR-522, research R93): for each sample event that is still on and has valid sample tickets,
    /// up to two of them are checked in by the sample door staff member at "North door" and "South door", through
    /// <see cref="CheckIn.Record"/>. At least one valid ticket per event stays unchecked, so a developer can try both outcomes. Only tickets without a
    /// check-in are used and an event stops at two seeded check-ins, so a second run adds nothing.
    /// </summary>
    private async Task SeedCheckInsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(DefaultOrganizerId);
        scope.ServiceProvider.GetRequiredService<CurrentUser>().Use(SampleDoorStaffId, SampleDoorStaffName);
        var dbContext = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        var now = clock.GetUtcNow();
        var events = await dbContext.Set<Event>()
            .Where(e => SeedEventIds.Contains(e.Id) && e.EndsAt > now)
            .Select(e => e.Id)
            .ToListAsync(cancellationToken);

        var added = 0;
        foreach (var eventId in events)
        {
            var already = await dbContext.Set<CheckIn>().CountAsync(c => c.EventId == eventId && c.StaffId == SampleDoorStaffId, cancellationToken);
            var room = SampleCheckInsPerEvent - already;
            if (room <= 0)
            {
                continue;
            }

            var candidates = await (
                    from t in dbContext.Set<Ticket>()
                    join l in dbContext.Set<OrderLine>() on t.OrderLineId equals l.Id
                    where t.EventId == eventId
                        && t.Status == TicketStatus.Valid
                        && !dbContext.Set<CheckIn>().Any(c => c.TicketId == t.Id)
                    orderby t.Code
                    select new { t.Id, l.TicketTypeId, l.TicketTypeName })
                .Take(room + 1)
                .ToListAsync(cancellationToken);
            // Always leave one valid ticket unchecked, so a developer can try both outcomes.
            foreach (var candidate in candidates.Take(Math.Min(room, candidates.Count - 1)))
            {
                var gate = (already + added) % 2 == 0 ? "North door" : "South door";
                dbContext.Add(CheckIn.Record(eventId, candidate.Id, candidate.TicketTypeId, candidate.TicketTypeName, now, gate, SampleDoorStaffId, SampleDoorStaffName));
                added++;
            }
        }

        if (added > 0)
        {
            DiscardDomainEvents(dbContext);
            await dbContext.SaveChangesAsync(cancellationToken);
            LogSeededCheckIns(logger, added, environment.EnvironmentName);
        }
    }

    /// <summary>
    /// Feature 012 (research R136): notification settings for the default organizer (on, its own name as sender, attendee email on) and one
    /// alert preference for its sample administrator with an <c>order-paid</c> subscription by email, so the notification quickstart
    /// works at once. Each is added only when the organizer has none (the settings) or none for that user (the alert), so a re-run adds
    /// nothing and a developer's own change is kept.
    /// </summary>
    private async Task SeedNotificationsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(DefaultOrganizerId);
        var dbContext = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();

        var added = 0;
        if (!await dbContext.NotificationSettings.AnyAsync(cancellationToken))
        {
            dbContext.Add(NotificationSettings.Create(true, NotificationSettings.DefaultLanguage, "Default organizer", null, null, true, false));
            added++;
        }

        if (!await dbContext.AlertPreferences.AnyAsync(a => a.UserId == SampleAdminUserId, cancellationToken))
        {
            dbContext.Add(AlertPreference.Create(SampleAdminUserId, SampleAdminEmail, null, [new AlertSubscriptionRequest(AlertKind.OrderPaid, ChannelRules.Email)]));
            added++;
        }

        if (added > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            LogSeededNotifications(logger, added, environment.EnvironmentName);
        }
    }

    /// <summary>
    /// Seed rows are not business activity: the domain events their entities raised are forgotten, so the seeder never writes an outbox
    /// row, whether or not <c>Messaging:Enabled</c> is on (otherwise a host start would flood the outbox and, with notifications on,
    /// send confirmations for orders nobody placed).
    /// </summary>
    private static void DiscardDomainEvents(TicketingDbContext dbContext)
    {
        dbContext.ChangeTracker.DetectChanges();
        foreach (var entry in dbContext.ChangeTracker.Entries<IRaisesDomainEvents>().ToList())
        {
            entry.Entity.ClearPendingDomainEvents();
        }
    }

    private const string SampleAdminUserId = "test-admin";

    private const string SampleAdminEmail = "admin@example.test";

    private const string SampleDoorStaffId = "dora";

    private const string SampleDoorStaffName = "Dora Door";

    private const int SampleCheckInsPerEvent = 2;
    private static Order? TryBuildSampleOrder(Event sampleEvent, TicketType type, string attendee, string key, string status, DateTimeOffset now, ITicketCodeGenerator codes)
    {
        try
        {
            // An expired order was placed long enough ago for its hold to have ended.
            var placedAt = status == "expired" ? now.AddHours(-1) : now;
            var order = Order.Place(
                sampleEvent,
                [new OrderLineRequest(type.Id, 2)],
                attendee == FirstAttendee ? "Ada Attendee" : "Bob Buyer",
                attendee == FirstAttendee ? "ada@example.com" : "bob@example.com",
                attendee,
                key,
                TicketCounts.None,
                placedAt,
                holdMinutes: 15,
                maxTickets: 10,
                codes.NewCode);
            switch (status)
            {
                case "paid" when order.Status == OrderStatus.AwaitingPayment:
                    order.CompletePayment(order.StartPayment(key, now, 10, 5).Id, $"ch_sbx_{Guid.NewGuid():N}", now, codes.NewCode);
                    break;
                case "cancelled":
                    order.Cancel(now);
                    break;
                case "expired":
                    order.Expire(now);
                    break;
                case "refunded":
                    order.CompletePayment(order.StartPayment(key, now, 10, 5).Id, $"ch_sbx_{Guid.NewGuid():N}", now, codes.NewCode);
                    order.CompleteRefund(order.StartRefund(key, now).Id, $"re_sbx_{Guid.NewGuid():N}", now);
                    break;
                default:
                    break;
            }

            return order;
        }
        catch (Exception ex) when (ex is DomainValidationException or DomainConflictException)
        {
            return null;
        }
    }

    private const string FirstAttendee = "seed-attendee-1";

    private const string SecondAttendee = "seed-attendee-2";

    private static TicketType? TryAddTicketType(Event sampleEvent, string name, decimal price, int quantity, DateTimeOffset now)
    {
        try
        {
            return sampleEvent.AddTicketType(name, null, price, SampleCurrency, quantity, null, null, now);
        }
        catch (Exception ex) when (ex is DomainValidationException or DomainConflictException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} sample notification records in {Environment}")]
    private static partial void LogSeededNotifications(ILogger logger, int count, string environment);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} sample check-ins in {Environment}")]
    private static partial void LogSeededCheckIns(ILogger logger, int count, string environment);
    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} sample organizers in {Environment}")]
    private static partial void LogSeededOrganizers(ILogger logger, int count, string environment);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} sample venues in {Environment}")]
    private static partial void LogSeededVenues(ILogger logger, int count, string environment);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} sample events in {Environment}")]
    private static partial void LogSeeded(ILogger logger, int count, string environment);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} sample orders in {Environment}")]
    private static partial void LogSeededOrders(ILogger logger, int count, string environment);

    [LoggerMessage(Level = LogLevel.Information, Message = "Gave {Venues} sample events a venue and added {TicketTypes} sample ticket types in {Environment}")]
    private static partial void LogSeededTicketTypes(ILogger logger, int venues, int ticketTypes, string environment);

    private sealed record VenueSample(
        Guid Id,
        Guid OrganizerId,
        string Name,
        string AddressLine1,
        string City,
        string PostalCode,
        string Country,
        string TimeZone,
        int Capacity);

    private sealed record EventSample(
        int Number,
        string Title,
        string Description,
        int DaysFromToday,
        int StartHourUtc,
        int Hours,
        Guid VenueId,
        (string Name, decimal Price, int Quantity)[] TicketTypes)
    {
        public Guid Id { get; } = Guid.Parse($"0193f1d2-5eed-7000-8000-{Number:x12}");
    }
}
