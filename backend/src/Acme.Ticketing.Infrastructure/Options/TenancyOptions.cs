using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Options;

/// <summary>
/// Settings section <c>Tenancy</c>. In feature 001 every request acts for this one organizer;
/// feature 002 takes the tenant from a validated token claim instead (research R8).
/// </summary>
public sealed class TenancyOptions
{
    public const string SectionName = "Tenancy";

    public Guid DefaultTenantId { get; set; }
}

public sealed class TenancyOptionsValidator : IValidateOptions<TenancyOptions>
{
    public ValidateOptionsResult Validate(string? name, TenancyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.DefaultTenantId == Guid.Empty
            ? ValidateOptionsResult.Fail("Tenancy:DefaultTenantId must be a non-empty GUID.")
            : ValidateOptionsResult.Success;
    }
}
