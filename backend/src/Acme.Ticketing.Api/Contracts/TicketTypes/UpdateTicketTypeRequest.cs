using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.TicketTypes;

/// <summary>
/// Body of <c>PUT /api/v1/events/{eventId}/ticket-types/{id}</c>: replaces every field
/// (contracts/ticket-types-api.md Update). <see cref="Version"/> is nullable so a missing value is a field error.
/// </summary>
public sealed record UpdateTicketTypeRequest(
    string? Name,
    string? Description,
    decimal? Price,
    string? Currency,
    int? Quantity,
    DateTimeOffset? SalesStartsAt,
    DateTimeOffset? SalesEndsAt,
    long? Version);

/// <summary>Create's field rules plus a required version.</summary>
public sealed class UpdateTicketTypeRequestValidator : AbstractValidator<UpdateTicketTypeRequest>
{
    public UpdateTicketTypeRequestValidator()
    {
        RuleFor(r => r.Name).ValidName();
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.Currency).ValidCurrency();
        RuleFor(r => r.Price).ValidPrice(r => r.Currency);
        RuleFor(r => r.Quantity).ValidQuantity();
        RuleFor(r => r.SalesEndsAt).ValidSalesEnd(r => r.SalesStartsAt);
        RuleFor(r => r.Version)
            .NotNull().WithMessage("Version is required: send the version you last read.")
            .GreaterThan(0).WithMessage("Version must be a positive number.");
    }
}
