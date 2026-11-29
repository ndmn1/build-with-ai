using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Tenancy;

/// <summary>
/// Feature 001 tenant source: the configured default organizer. Never read from the request
/// (FR-022). Feature 002 replaces this registration with a claims-based implementation.
/// </summary>
public sealed class ConfiguredTenantContext(IOptions<TenancyOptions> options) : ITenantContext
{
    public Guid TenantId { get; } = options.Value.DefaultTenantId;
}
