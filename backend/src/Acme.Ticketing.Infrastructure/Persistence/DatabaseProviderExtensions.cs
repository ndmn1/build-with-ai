using Acme.Ticketing.Infrastructure.Options;
using Microsoft.EntityFrameworkCore;

namespace Acme.Ticketing.Infrastructure.Persistence;

/// <summary>
/// The one place that knows which database provider is in use (DAT-02, research R9). Adding a
/// provider means adding a <c>case</c> here and a migrations folder, with no change elsewhere.
/// </summary>
public static class DatabaseProviderExtensions
{
    public static DbContextOptionsBuilder UseConfiguredProvider(this DbContextOptionsBuilder builder, DatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);

        switch (options.GetProviderKind())
        {
            case DatabaseProvider.PostgreSql:
                builder.UseNpgsql(
                    options.ConnectionString,
                    npgsql => npgsql.MigrationsAssembly(typeof(DatabaseProviderExtensions).Assembly.GetName().Name));
                break;
            default:
                throw new NotSupportedException($"Database provider '{options.Provider}' is not supported.");
        }

        return builder.UseSnakeCaseNamingConvention();
    }
}
