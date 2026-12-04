using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Orders;
using FluentValidation;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Contracts.Orders;

/// <summary>
/// Body of <c>POST /api/v1/me/orders</c> (contracts/my-orders-api.md "Place"). Members are nullable so a missing value is
/// reported by the validator as a field error.
/// </summary>
public sealed record PlaceOrderRequest(Guid? EventId, string? BuyerName, string? BuyerEmail, IReadOnlyList<PlaceOrderLineRequest>? Lines);

/// <summary>One line of <see cref="PlaceOrderRequest"/>: a ticket type of the event and how many admissions of it.</summary>
public sealed record PlaceOrderLineRequest(Guid? TicketTypeId, int? Quantity);

/// <summary>
/// data-model.md "Validation summary": every field rule is listed at once; the domain checks them again, plus the rules that
/// need the event, its ticket types and the availability (API-04).
/// </summary>
public sealed class PlaceOrderRequestValidator : AbstractValidator<PlaceOrderRequest>
{
    public PlaceOrderRequestValidator(IOptions<OrdersOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var maxTickets = options.Value.MaxTicketsPerOrder;

        RuleFor(r => r.EventId)
            .Must(id => id is { } value && value != Guid.Empty)
            .WithMessage("Event ID is required.");
        RuleFor(r => r.BuyerName)
            .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage(Order.BuyerNameRequiredMessage)
            .Must(name => name is null || name.Trim().Length <= Order.BuyerNameMaxLength)
            .WithMessage($"Buyer name must be at most {Order.BuyerNameMaxLength} characters.");
        RuleFor(r => r.BuyerEmail).Must(Order.IsValidEmail).WithMessage(Order.BuyerEmailMessage);

        RuleFor(r => r.Lines)
            .Must(lines => lines is { Count: >= 1 and <= Order.MaxLines })
            .WithMessage(Order.LinesCountMessage)
            .Must(lines => lines is null || lines.Sum(l => Math.Max(0L, l?.Quantity ?? 0)) <= maxTickets)
            .WithMessage(Order.MaxTicketsMessage(maxTickets));

        RuleForEach(r => r.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.TicketTypeId)
                .Must(id => id is { } value && value != Guid.Empty)
                .WithMessage("Ticket type ID is required.");
            line.RuleFor(l => l.Quantity)
                .Must(quantity => quantity is >= 1)
                .WithMessage(Order.QuantityMessage);
        });

        // A repeated ticket type is reported on each repeat's own line.
        RuleFor(r => r)
            .Custom((request, context) =>
            {
                if (request.Lines is null)
                {
                    return;
                }

                var seen = new HashSet<Guid>();
                for (var i = 0; i < request.Lines.Count; i++)
                {
                    if (request.Lines[i]?.TicketTypeId is { } id && id != Guid.Empty && !seen.Add(id))
                    {
                        context.AddFailure(Order.Fields.LineTicketTypeId(i), Order.DuplicateTicketTypeMessage);
                    }
                }
            });
    }
}
