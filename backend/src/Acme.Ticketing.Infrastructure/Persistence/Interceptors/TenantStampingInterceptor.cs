using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Acme.Ticketing.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Stamps the current tenant on every inserted <see cref="ITenantOwned"/> entity and keeps it from
/// ever changing on update (FR-022). The tenant never comes from the request.
/// </summary>
public sealed class TenantStampingInterceptor(ITenantContext tenantContext) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Apply(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Apply(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Apply(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();

        foreach (var entry in context.ChangeTracker.Entries<ITenantOwned>())
        {
            var tenantId = entry.Property(nameof(ITenantOwned.TenantId));
            if (entry.State == EntityState.Added)
            {
                tenantId.CurrentValue = tenantContext.TenantId;
            }
            else if (entry.State == EntityState.Modified)
            {
                tenantId.CurrentValue = tenantId.OriginalValue;
                tenantId.IsModified = false;
            }
        }
    }
}
