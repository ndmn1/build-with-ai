using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.Events;

/// <summary>
/// Body of <c>PUT /api/v1/events/{id}</c>: replaces every editable field (contracts/events-api.md Update).
/// <see cref="Version"/> is nullable so a missing value is a field error, not a default of 0. A full replace:
/// a missing or null <c>venueId</c> removes the venue (contracts/events-api-changes.md).
/// </summary>
public sealed record UpdateEventRequest(
    string? Title,
    string? Description,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    long? Version,
    Guid? VenueId = null);

/// <summary>
/// Create's field rules plus a required version. Whether the start may be in the past depends on the
/// stored start, so that rule belongs to the domain.
/// </summary>
public sealed class UpdateEventRequestValidator : AbstractValidator<UpdateEventRequest>
{
    public UpdateEventRequestValidator()
    {
        RuleFor(r => r.Title).ValidTitle();
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.StartsAt).NotNull().WithMessage("Start is required.");
        RuleFor(r => r.EndsAt).ValidEnd(r => r.StartsAt);
        RuleFor(r => r.Version)
            .NotNull().WithMessage("Version is required: send the version you last read.")
            .GreaterThan(0).WithMessage("Version must be a positive number.");
    }
}
