namespace Acme.Ticketing.Domain.Common;

/// <summary>
/// A domain rule whose answer is a conflict with the current state (409), not a field error (400): for
/// example a ticket type name already used in its event (data-model.md "Aggregate rules" #6). The message is
/// client-safe and becomes the 409 <c>detail</c>.
/// </summary>
public sealed class DomainConflictException : Exception
{
    public DomainConflictException()
        : base("The change conflicts with the current state.")
    {
    }

    public DomainConflictException(string message)
        : base(message)
    {
    }

    public DomainConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
