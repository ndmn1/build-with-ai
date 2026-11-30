namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// The actor recorded in audit fields and audit records: the signed-in user's identifier claim and display
/// name, or <c>"system"</c> with no display name for work outside a request (research R26).
/// </summary>
public interface ICurrentUser
{
    string UserId { get; }

    /// <summary>The display name from the credential, or <see langword="null"/> when it had none. Never an email address.</summary>
    string? DisplayName { get; }
}
