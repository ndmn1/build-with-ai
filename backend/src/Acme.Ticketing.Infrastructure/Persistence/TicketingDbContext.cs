using System.Reflection;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.CheckIns;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.Orders;
using Acme.Ticketing.Domain.Organizers;
using Acme.Ticketing.Domain.TicketTypes;
using Acme.Ticketing.Domain.Venues;
using Acme.Ticketing.Infrastructure.Idempotency;
using Acme.Ticketing.Infrastructure.Jobs;
using Acme.Ticketing.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence;

/// <summary>
/// The EF Core context. Every <see cref="ITenantOwned"/> entity gets the named query filter
/// <see cref="TenantFilter"/> and every <see cref="ISoftDeletable"/> entity gets
/// <see cref="SoftDeleteFilter"/>, so they can be bypassed one at a time in reviewed cases
/// (research R7, R8; constitution II).
/// </summary>
public sealed class TicketingDbContext(DbContextOptions<TicketingDbContext> options, ITenantContext tenantContext)
    : DbContext(options)
{
    public const string TenantFilter = "Tenant";

    public const string SoftDeleteFilter = "SoftDelete";

    private static readonly MethodInfo ApplyTenantFilterMethod =
        typeof(TicketingDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static readonly MethodInfo ApplySoftDeleteFilterMethod =
        typeof(TicketingDbContext).GetMethod(nameof(ApplySoftDeleteFilter), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>The organizer list. Not tenant-scoped: the organizer is the tenant.</summary>
    public DbSet<Organizer> Organizers => Set<Organizer>();

    /// <summary>Append-only audit records of the current tenant (research R29, R30).</summary>
    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();

    /// <summary>The current tenant's venues.</summary>
    public DbSet<Venue> Venues => Set<Venue>();

    /// <summary>The current tenant's ticket types; changed only through their event (research R39).</summary>
    public DbSet<TicketType> TicketTypes => Set<TicketType>();

    /// <summary>The current tenant's orders (not deleted), with their lines, payments and tickets (feature 004).</summary>
    public DbSet<Order> Orders => Set<Order>();

    /// <summary>The current tenant's check-ins: append-only, one per ticket (feature 006).</summary>
    public DbSet<CheckIn> CheckIns => Set<CheckIn>();

    /// <summary>The current tenant's claimed idempotency keys (research R57).</summary>
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    /// <summary>The lease and schedule row of each background job (research R69). Global, not tenant-owned.</summary>
    public DbSet<JobLease> JobLeases => Set<JobLease>();

    /// <summary>Items that failed on their last visit by a job, of the current tenant (research R72).</summary>
    public DbSet<JobItemFailure> JobItemFailures => Set<JobItemFailure>();

    /// <summary>The one row that makes every kept cache answer unusable when raised (feature 011). Global, no tenant data.</summary>
    public DbSet<CacheEpochRow> CacheEpoch => Set<CacheEpochRow>();

    /// <summary>Read per query by the tenant filter, so each context instance uses its own tenant.</summary>
    private Guid CurrentTenantId => tenantContext.TenantId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TicketingDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            var clrType = entityType.ClrType;

            if (typeof(Entity).IsAssignableFrom(clrType))
            {
                modelBuilder.Entity(clrType).Property(nameof(Entity.Version)).IsConcurrencyToken();
            }

            if (typeof(ITenantOwned).IsAssignableFrom(clrType))
            {
                ApplyTenantFilterMethod.MakeGenericMethod(clrType).Invoke(this, [modelBuilder]);
            }

            if (typeof(ISoftDeletable).IsAssignableFrom(clrType))
            {
                ApplySoftDeleteFilterMethod.MakeGenericMethod(clrType).Invoke(null, [modelBuilder]);
            }
        }
    }

    private void ApplyTenantFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantOwned =>
        modelBuilder.Entity<TEntity>().HasQueryFilter(TenantFilter, e => e.TenantId == CurrentTenantId);

    private static void ApplySoftDeleteFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ISoftDeletable =>
        modelBuilder.Entity<TEntity>().HasQueryFilter(SoftDeleteFilter, e => !e.IsDeleted);
}
