using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Options;

/// <summary>Database providers the service can run on. Only PostgreSQL is implemented (research R9).</summary>
public enum DatabaseProvider
{
    PostgreSql,
}

/// <summary>Settings section <c>Database</c> (contracts/configuration.md, CB-04, DAT-03).</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>
    /// Bound as text so an unsupported value fails options validation with a clear message instead of
    /// a binder exception.
    /// </summary>
    public string Provider { get; set; } = nameof(DatabaseProvider.PostgreSql);

    [Required(ErrorMessage = "Database:ConnectionString is required. Set it with user secrets locally or an environment variable (Database__ConnectionString) when deployed.")]
    public string ConnectionString { get; set; } = string.Empty;

    public bool ApplyMigrationsOnStartup { get; set; }

    /// <summary>The parsed provider. A method, not a property, so validation never evaluates it on a bad value.</summary>
    public DatabaseProvider GetProviderKind() => Enum.Parse<DatabaseProvider>(Provider, ignoreCase: true);

    internal static bool IsSupportedProvider(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && !char.IsDigit(value.Trim()[0])
        && Enum.TryParse<DatabaseProvider>(value, ignoreCase: true, out var provider)
        && Enum.IsDefined(provider);
}

/// <summary>Rules for <see cref="DatabaseOptions"/> that DataAnnotations can't express.</summary>
public sealed class DatabaseOptionsValidator(IHostEnvironment environment) : IValidateOptions<DatabaseOptions>
{
    public ValidateOptionsResult Validate(string? name, DatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (!DatabaseOptions.IsSupportedProvider(options.Provider))
        {
            failures.Add(
                $"Database:Provider '{options.Provider}' is not supported. Supported values: {string.Join(", ", Enum.GetNames<DatabaseProvider>())}.");
        }

        if (options.ApplyMigrationsOnStartup && environment.IsProduction())
        {
            failures.Add(
                "Database:ApplyMigrationsOnStartup must be false in Production. Apply migrations with the migration bundle instead.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
