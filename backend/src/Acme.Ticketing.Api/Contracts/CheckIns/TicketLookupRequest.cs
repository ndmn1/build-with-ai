using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.CheckIns;

/// <summary>
/// Body of <c>POST /api/v1/events/{eventId}/ticket-lookups</c> (contracts/attendance-and-lookup-api.md). A POST so the
/// ticket code, a secret, is in the body and never in a URL; <see cref="ToString"/> leaves it out.
/// </summary>
public sealed record TicketLookupRequest(string? TicketCode)
{
    public override string ToString() => "TicketLookupRequest { TicketCode = *** }";
}

public sealed class TicketLookupRequestValidator : AbstractValidator<TicketLookupRequest>
{
    public TicketLookupRequestValidator()
    {
        RuleFor(r => r.TicketCode)
            .Must(code => !string.IsNullOrWhiteSpace(code))
            .WithMessage("A ticket code is required.");
    }
}
