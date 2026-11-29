using Acme.Ticketing.Infrastructure.Options;
using Acme.Ticketing.Infrastructure.Persistence.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Persistence;

/// <summary>
/// Startup database work. Applies pending migrations only when
/// <c>Database:ApplyMigrationsOnStartup=true</c>, which validation forbids in Production (DAT-03), then
/// seeds sample data in Development and Testing only (DAT-06).
/// </summary>
public sealed partial class DatabaseInitializerHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<DatabaseOptions> options,
    IHostEnvironment environment,
    ILogger<DatabaseInitializerHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        if (options.Value.ApplyMigrationsOnStartup)
        {
            var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
            LogApplyingMigrations(logger, environment.EnvironmentName);
            await db.Database.MigrateAsync(cancellationToken);
        }

        if (DevDataSeeder.IsEnabledFor(environment))
        {
            await scope.ServiceProvider.GetRequiredService<DevDataSeeder>().SeedAsync(cancellationToken);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying pending database migrations in {Environment}")]
    private static partial void LogApplyingMigrations(ILogger logger, string environment);
}
