using Acme.Ticketing.Domain.Reference;
using Acme.Ticketing.Domain.TicketTypes;
using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.TicketTypes;

/// <summary>
/// Body of <c>POST /api/v1/events/{eventId}/ticket-types</c> (contracts/ticket-types-api.md Create). Members are
/// nullable so a missing value is reported by the validator as a field error. Sales times need <c>Z</c> or an offset.
/// </summary>
public sealed record CreateTicketTypeRequest(
    string? Name,
    string? Description,
    decimal? Price,
    string? Currency,
    int? Quantity,
    DateTimeOffset? SalesStartsAt,
    DateTimeOffset? SalesEndsAt);

public sealed class CreateTicketTypeRequestValidator : AbstractValidator<CreateTicketTypeRequest>
{
    public CreateTicketTypeRequestValidator()
    {
        RuleFor(r => r.Name).ValidName();
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.Currency).ValidCurrency();
        RuleFor(r => r.Price).ValidPrice(r => r.Currency);
        RuleFor(r => r.Quantity).ValidQuantity();
        RuleFor(r => r.SalesEndsAt).ValidSalesEnd(r => r.SalesStartsAt);
    }
}

/// <summary>
/// Field rules shared by create and update (data-model.md "<c>TicketType</c> field rules"); the domain enforces the
/// same rules again, and the rules that need the event or its other ticket types (API-04).
/// </summary>
internal static class TicketTypeFieldRules
{
    public static IRuleBuilderOptions<T, string?> ValidName<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage(TicketType.NameRequiredMessage)
            .Must(name => name is null || name.Trim().Length <= TicketType.NameMaxLength)
            .WithMessage($"Name must be at most {TicketType.NameMaxLength} characters.");

    public static IRuleBuilderOptions<T, string?> ValidDescription<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .MaximumLength(TicketType.DescriptionMaxLength)
            .WithMessage($"Description must be at most {TicketType.DescriptionMaxLength} characters.");

    public static IRuleBuilderOptions<T, string?> ValidCurrency<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(currency => CurrencyCodes.TryNormalize(currency, out _)).WithMessage(TicketType.CurrencyMessage);

    /// <summary>Range always; decimal places only when the currency is known (an unknown one is its own error).</summary>
    public static IRuleBuilderOptions<T, decimal?> ValidPrice<T>(this IRuleBuilder<T, decimal?> rule, Func<T, string?> currency) =>
        rule
            .NotNull().WithMessage("Price is required.")
            .Must(price => price is null or (>= 0 and <= TicketType.MaxPrice)).WithMessage(TicketType.PriceRangeMessage)
            .Must((request, price) => price is not { } p
                || !CurrencyCodes.TryNormalize(currency(request), out var code)
                || CurrencyCodes.HasValidScale(p, code))
            .WithMessage((request, _) => CurrencyCodes.TryNormalize(currency(request), out var code)
                ? TicketType.PriceDecimalsMessage(code)
                : TicketType.CurrencyMessage);

    public static IRuleBuilderOptions<T, int?> ValidQuantity<T>(this IRuleBuilder<T, int?> rule) =>
        rule
            .Must(quantity => quantity is >= TicketType.MinQuantity and <= TicketType.MaxQuantity)
            .WithMessage(TicketType.QuantityMessage);

    public static IRuleBuilderOptions<T, DateTimeOffset?> ValidSalesEnd<T>(this IRuleBuilder<T, DateTimeOffset?> rule, Func<T, DateTimeOffset?> start) =>
        rule
            .Must((request, end) => start(request) is not { } s || end is not { } e || e > s)
            .WithMessage(TicketType.SalesPeriodMessage);
}
