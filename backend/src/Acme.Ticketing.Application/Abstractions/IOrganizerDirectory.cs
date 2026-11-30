namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// The organizer list (FR-109, FR-128). Read on every organizer request and never cached, so a suspension or
/// reactivation applies on the next request; a cached decorator is the Phase 2 seam (INT-04).
/// </summary>
public interface IOrganizerDirectory
{
    /// <summary>True when the organizer is on the list and active.</summary>
    Task<bool> IsActiveAsync(Guid organizerId, CancellationToken cancellationToken);
}
