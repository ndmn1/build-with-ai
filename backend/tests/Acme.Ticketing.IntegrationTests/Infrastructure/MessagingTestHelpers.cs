using Acme.Ticketing.Infrastructure.Messaging;
using Acme.Ticketing.Infrastructure.Notifications;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>Reads and waits on the outbox, consumed, dead and notification rows of every organizer (feature 012 T026). Tests only: the <c>Tenant</c> filter is ignored on purpose.</summary>
public static class MessagingTestHelpers
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Settings for a host with only the event messaging on, the Memory transport and short poll and retry times (no Mailpit, broker or Redis
    /// needed, whatever <c>ACME_TEST_MESSAGING</c> says). Use with <c>MessagingMode = Off</c> so these keys are the whole configuration.
    /// </summary>
    public static Dictionary<string, string?> MemorySettings(bool workers = true, params (string Key, string? Value)[] more)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Messaging:Enabled"] = "true",
            ["Messaging:Provider"] = "Memory",
            ["Messaging:WorkersEnabled"] = workers ? "true" : "false",
            ["Messaging:Outbox:PollIntervalMilliseconds"] = "100",
            ["Messaging:Consumers:RetryBaseSeconds"] = "1",
            ["Messaging:Consumers:RetryMaxSeconds"] = "4",
            ["Messaging:Outbox:BreakerOpenSeconds"] = "1",
        };
        foreach (var (key, value) in more)
        {
            settings[key] = value;
        }

        return settings;
    }

    /// <summary>Waits until <paramref name="condition"/> is true, polling every 50 ms; throws <see cref="TimeoutException"/> naming <paramref name="what"/>.</summary>
    public static async Task WaitUntilAsync(Func<Task<bool>> condition, string what, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (!await condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException($"Timed out waiting for {what}.");
            }

            await Task.Delay(50);
        }
    }

    /// <summary>Waits until no outbox row is unpublished (the relay has published and marked everything).</summary>
    public static Task WaitUntilOutboxDrainedAsync(this ApiFactory factory, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return WaitUntilAsync(async () => (await UnpublishedOutboxCountAsync(factory.ConnectionString)) == 0, "the outbox to drain", timeout);
    }

    public static async Task<int> UnpublishedOutboxCountAsync(string connectionString)
    {
        await using var db = Open(connectionString);
        return await db.OutboxMessages.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).CountAsync(m => m.PublishedAt == null);
    }

    public static async Task<IReadOnlyList<OutboxMessage>> OutboxAsync(string connectionString, string? type = null, Guid? tenantId = null)
    {
        await using var db = Open(connectionString);
        var query = db.OutboxMessages.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).AsNoTracking();
        if (type is not null)
        {
            query = query.Where(m => m.Type == type);
        }

        if (tenantId is not null)
        {
            query = query.Where(m => m.TenantId == tenantId);
        }

        return await query.OrderBy(m => m.Id).ToListAsync();
    }

    public static async Task<IReadOnlyList<ConsumedMessage>> ConsumedAsync(string connectionString, string? consumer = null)
    {
        await using var db = Open(connectionString);
        var query = db.ConsumedMessages.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).AsNoTracking();
        if (consumer is not null)
        {
            query = query.Where(m => m.Consumer == consumer);
        }

        return await query.OrderBy(m => m.ProcessedAt).ToListAsync();
    }

    public static async Task<IReadOnlyList<DeadEventRow>> DeadAsync(string connectionString, string? consumer = null)
    {
        await using var db = Open(connectionString);
        var query = db.DeadEvents.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).AsNoTracking();
        if (consumer is not null)
        {
            query = query.Where(d => d.Consumer == consumer);
        }

        return await query.OrderBy(d => d.DeadAt).ToListAsync();
    }

    public static async Task<IReadOnlyList<NotificationMessageRow>> NotificationsAsync(string connectionString, Guid? tenantId = null)
    {
        await using var db = Open(connectionString);
        var query = db.NotificationMessages.IgnoreQueryFilters([TicketingDbContext.TenantFilter]).AsNoTracking();
        if (tenantId is not null)
        {
            query = query.Where(m => m.TenantId == tenantId);
        }

        return await query.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync();
    }

    private static TicketingDbContext Open(string connectionString) => PostgresFixture.CreateDbContext(connectionString, Guid.Empty);
}
