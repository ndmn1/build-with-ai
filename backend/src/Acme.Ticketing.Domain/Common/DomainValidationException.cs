namespace Acme.Ticketing.Domain.Common;

/// <summary>
/// A domain rule was broken. <see cref="Field"/> is the camelCase name of the offending field, so the
/// API can report it in the same shape as request validation errors (research R4).
/// </summary>
public sealed class DomainValidationException : Exception
{
    public DomainValidationException(string field, string message)
        : base(message)
    {
        Field = field;
    }

    public DomainValidationException()
        : this(string.Empty, "A domain rule was broken.")
    {
    }

    public DomainValidationException(string message)
        : this(string.Empty, message)
    {
    }

    public DomainValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
        Field = string.Empty;
    }

    public string Field { get; }
}
