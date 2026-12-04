using Acme.Ticketing.Domain.CheckIns;
using FluentValidation;

namespace Acme.Ticketing.Api.Contracts.CheckIns;

/// <summary>
/// Body of <c>POST /api/v1/events/{eventId}/check-ins</c> (contracts/check-ins-api.md). The ticket code is a secret: it is
/// refused as "not recognized" when it is not a code, never stored or logged in full, so <see cref="ToString"/> leaves it out.
/// Unknown fields (<c>tenantId</c>, <c>staffId</c>) are ignored: the organizer and the staff member come from the token.
/// </summary>
public sealed record CheckInRequest(string? TicketCode, string? Gate)
{
    public override string ToString() => "CheckInRequest { TicketCode = ***, Gate = " + Gate + " }";
}

public sealed class CheckInRequestValidator : AbstractValidator<CheckInRequest>
{
    public CheckInRequestValidator()
    {
        RuleFor(r => r.TicketCode)
            .Must(code => !string.IsNullOrWhiteSpace(code))
            .WithMessage("A ticket code is required.");
        RuleFor(r => r.Gate)
            .Must(gate => gate is null || gate.Trim().Length <= CheckIn.GateMaxLength)
            .WithMessage(CheckIn.GateTooLongMessage);
    }
}
