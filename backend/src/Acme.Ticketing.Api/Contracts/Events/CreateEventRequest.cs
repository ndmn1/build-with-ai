using Acme.Ticketing.Domain.Events;
using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.Events;

/// <summary>
/// Body of <c>POST /api/v1/events</c> (contracts/events-api.md Create). Members are nullable so a missing
/// value is reported by the validator as a field error. Any other property in the body is ignored. <c>venueId</c> is
/// optional: one of the caller's organizer's venues, or none (contracts/events-api-changes.md).
/// </summary>
public sealed record CreateEventRequest(string? Title, string? Description, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, Guid? VenueId = null);

public sealed class CreateEventRequestValidator : AbstractValidator<CreateEventRequest>
{
    public CreateEventRequestValidator(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        RuleFor(r => r.Title).ValidTitle();
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.StartsAt)
            .NotNull().WithMessage("Start is required.")
            .Must(start => start is null || start >= clock.GetUtcNow()).WithMessage("Start must not be in the past.");
        RuleFor(r => r.EndsAt).ValidEnd(r => r.StartsAt);
    }
}

/// <summary>Field rules shared by create and update; the domain enforces the same rules again (API-04).</summary>
internal static class EventFieldRules
{
    public static IRuleBuilderOptions<T, string?> ValidTitle<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .Must(title => !string.IsNullOrWhiteSpace(title)).WithMessage("Title is required.")
            .Must(title => title is null || title.Trim().Length <= Event.TitleMaxLength)
            .WithMessage($"Title must be at most {Event.TitleMaxLength} characters.");

    public static IRuleBuilderOptions<T, string?> ValidDescription<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .MaximumLength(Event.DescriptionMaxLength)
            .WithMessage($"Description must be at most {Event.DescriptionMaxLength} characters.");

    public static IRuleBuilderOptions<T, DateTimeOffset?> ValidEnd<T>(this IRuleBuilder<T, DateTimeOffset?> rule, Func<T, DateTimeOffset?> start) =>
        rule
            .NotNull().WithMessage("End is required.")
            .Must((request, end) => start(request) is not { } s || end is not { } e || e > s)
            .WithMessage("End must be after start.");
}
