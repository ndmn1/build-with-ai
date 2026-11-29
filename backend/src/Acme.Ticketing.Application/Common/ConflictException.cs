namespace Acme.Ticketing.Application.Common;

/// <summary>
/// The change conflicts with the current state (stale version, lost race, or a database
/// constraint). <see cref="Exception.Message"/> is client-safe and becomes the 409 <c>detail</c>.
/// </summary>
public sealed class ConflictException : Exception
{
    public ConflictException()
        : base("The request conflicts with the current state of the resource.")
    {
    }

    public ConflictException(string message)
        : base(message)
    {
    }

    public ConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The detail returned for a stale, resent or racing update of a resource.</summary>
    public static string StaleVersionDetail(string resource) =>
        $"The {resource} was changed by someone else. Fetch it again and retry.";
}
