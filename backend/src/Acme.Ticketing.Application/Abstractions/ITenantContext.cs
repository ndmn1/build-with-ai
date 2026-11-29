namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// The organizer (tenant) the current operation acts for. Feature 001 reads a configured default;
/// feature 002 replaces the implementation with a validated token claim (FR-040).
/// </summary>
public interface ITenantContext
{
    Guid TenantId { get; }
}
