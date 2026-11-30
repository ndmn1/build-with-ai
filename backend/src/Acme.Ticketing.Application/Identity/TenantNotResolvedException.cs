namespace Acme.Ticketing.Application.Identity;

/// <summary>
/// Data of an organizer was requested but no organizer is set for this operation. A programming error, never
/// a client error: requests without an organizer are refused with 403 before any data is read.
/// </summary>
public sealed class TenantNotResolvedException : InvalidOperationException
{
    public TenantNotResolvedException()
        : base("No organizer is set for this operation, so no organizer data can be read or written.")
    {
    }

    public TenantNotResolvedException(string message)
        : base(message)
    {
    }

    public TenantNotResolvedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
