namespace Acme.Ticketing.Application.Abstractions;

/// <summary>
/// Cancelled only when the service shuts down. A started payment or refund calls the provider and records the outcome
/// with this token instead of the request-abort token, so a client that disconnects can't leave the attempt half
/// recorded (plan.md "Key design notes" resolution, OBS-06).
/// </summary>
public interface IApplicationStopping
{
    CancellationToken Token { get; }
}
