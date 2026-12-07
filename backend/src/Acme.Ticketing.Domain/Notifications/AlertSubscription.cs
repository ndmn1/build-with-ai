using Acme.Ticketing.Domain.DomainEvents;

namespace Acme.Ticketing.Domain.Notifications;

/// <summary>One requested subscription: an alert kind on a channel, and for <c>event-changed</c> the change kinds it cares about (none means all).</summary>
public sealed record AlertSubscriptionRequest(string Kind, string Channel, IReadOnlyList<string>? ChangeKinds = null);

/// <summary>
/// One alert a user asked for (data-model.md <c>alert_subscriptions</c>), owned by an <see cref="AlertPreference"/>; its key is
/// the preference, kind and channel. Created only by the preference, which has validated it.
/// </summary>
public sealed class AlertSubscription
{
    private AlertSubscription(string kind, string channel, string? changeKinds)
    {
        Kind = kind;
        Channel = channel;
        ChangeKinds = changeKinds;
    }

    public string Kind { get; private set; }

    public string Channel { get; private set; }

    /// <summary>Comma list of <see cref="EventChangeKind"/> values in their fixed order, only for <c>event-changed</c>; <see langword="null"/> means all.</summary>
    public string? ChangeKinds { get; private set; }

    /// <summary>The change kinds as a list; empty means all.</summary>
    public IReadOnlyList<string> ChangeKindList => ChangeKinds is null ? [] : ChangeKinds.Split(',');

    internal static AlertSubscription Create(string kind, string channel, IReadOnlyList<string>? changeKinds) =>
        new(kind, channel, changeKinds is { Count: > 0 } ? string.Join(',', EventChangeKind.Order(changeKinds)) : null);

    internal string Summary => $"{Kind}:{Channel}";
}
