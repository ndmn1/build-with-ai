using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Application.Identity;

/// <summary>
/// Scoped holder of the actor (research R26). The API sets it once per request from the validated
/// credential; work outside a request either sets it or keeps the <see cref="SystemUserId"/> actor.
/// </summary>
public sealed class CurrentUser : ICurrentUser
{
    public const string SystemUserId = "system";

    public string UserId { get; private set; } = SystemUserId;

    public string? DisplayName { get; private set; }

    public bool IsSet { get; private set; }

    /// <summary>Sets the actor for this scope. A second call throws, so the actor can't change mid-request.</summary>
    public void Use(string userId, string? displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (IsSet)
        {
            throw new InvalidOperationException("The current user is already set for this scope.");
        }

        UserId = userId;
        DisplayName = displayName;
        IsSet = true;
    }
}
