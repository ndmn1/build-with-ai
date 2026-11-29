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

    /// <summary>
    /// True when the conflict is a stale version or a lost race with another writer (not a broken
    /// database rule), so a caller that does not depend on the version may reload and try again.
    /// </summary>
    public bool IsConcurrentChange { get; private init; }

    /// <summary>A stale version or a lost race on <paramref name="resource"/>, with the contract detail.</summary>
    public static ConflictException ConcurrentChange(string resource, Exception? innerException = null) =>
        new(StaleVersionDetail(resource), innerException!) { IsConcurrentChange = true };

    /// <summary>The detail returned for a stale, resent or racing update of a resource.</summary>
    public static string StaleVersionDetail(string resource) =>
        $"The {resource} was changed by someone else. Fetch it again and retry.";
}
