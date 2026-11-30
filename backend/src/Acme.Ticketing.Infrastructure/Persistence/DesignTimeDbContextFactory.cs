using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Infrastructure.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Acme.Ticketing.Infrastructure.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c> (adding migrations, <c>has-pending-model-changes</c>, bundles). It
/// needs no secret and opens no connection, so CI can run the migration checks without a database.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<TicketingDbContext>
{
    public TicketingDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<TicketingDbContext>();
        builder.UseConfiguredProvider(new DatabaseOptions { ConnectionString = "Host=localhost;Database=acme_ticketing_design_time" });
        return new TicketingDbContext(builder.Options, new DesignTimeTenantContext());
    }

    /// <summary>Design time never queries, so no organizer is needed.</summary>
    private sealed class DesignTimeTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;

        public bool HasTenant => false;
    }
}
