namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// New ticket codes: 128 random bits as 26 Crockford Base32 characters (research R61). Behind an interface so the
/// Domain makes no crypto call and tests can be deterministic.
/// </summary>
public interface ITicketCodeGenerator
{
    string NewCode();
}
