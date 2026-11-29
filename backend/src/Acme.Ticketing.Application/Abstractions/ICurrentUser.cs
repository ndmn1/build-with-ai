namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// The actor recorded in audit fields. <c>"system"</c> in feature 001; the signed-in user from 002.
/// </summary>
public interface ICurrentUser
{
    string UserId { get; }
}
