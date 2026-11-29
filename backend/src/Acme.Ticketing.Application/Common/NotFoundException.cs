namespace Acme.Ticketing.Application.Common;

/// <summary>The requested resource does not exist for the current organizer. Maps to 404.</summary>
public sealed class NotFoundException : Exception
{
    public NotFoundException()
        : base("The resource was not found.")
    {
    }

    public NotFoundException(string message)
        : base(message)
    {
    }

    public NotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public static NotFoundException For(string resource, Guid id) =>
        new($"The {resource} '{id}' was not found.");
}
