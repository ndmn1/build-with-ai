using Acme.Ticketing.Domain.DomainEvents;

namespace Acme.Ticketing.Application.Messaging;

/// <summary>
/// A domain event on its way between the outbox and its consumers (contracts/events.md "Envelope"). <see cref="Data"/> holds
/// identifiers and counts only. An envelope that could not be read (unknown version or type, damaged body) has
/// <see cref="UnsupportedReason"/> set and <see cref="UnsupportedData"/> as its data: the consumer runner sets it aside as a
/// dead event instead of failing the transport.
/// </summary>
public sealed record MessageEnvelope(
    Guid MessageId,
    string? CorrelationId,
    string Type,
    int Version,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    EventData Data)
{
    /// <summary>The only version written today.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Why the body was not readable, or <see langword="null"/> for a supported envelope.</summary>
    public string? UnsupportedReason { get; init; }

    /// <summary>
    /// The W3C <c>traceparent</c> of the publisher, carried only as an AMQP header and never in the JSON body. Set by the transport on
    /// delivery so the consumer's span joins the trace of the request that caused the event.
    /// </summary>
    public string? Traceparent { get; init; }

    public bool IsSupported => UnsupportedReason is null;

    public static MessageEnvelope Unsupported(Guid messageId, string type, int version, Guid tenantId, string reason) =>
        new(messageId, null, type, version, DateTimeOffset.MinValue, tenantId, UnsupportedData.Instance) { UnsupportedReason = reason };
}

/// <summary>The type-specific <c>data</c> of an envelope. Never a name, email, phone, ticket code, money amount or payment detail.</summary>
public abstract record EventData;

/// <summary><c>ticket.purchased</c>, <c>order.paid</c>, <c>order.cancelled</c>, <c>order.refunded</c> and <c>order.expired</c>.</summary>
public sealed record OrderEventData(Guid OrderId, Guid EventId, IReadOnlyList<TicketTypeQuantity> TicketTypes) : EventData
{
    public bool Equals(OrderEventData? other) =>
        other is not null && OrderId == other.OrderId && EventId == other.EventId && TicketTypes.SequenceEqual(other.TicketTypes);

    public override int GetHashCode() => HashCode.Combine(OrderId, EventId, TicketTypes.Count);
}

/// <summary><c>checkin.admitted</c>.</summary>
public sealed record CheckInEventData(Guid EventId, Guid TicketId, Guid? TicketTypeId) : EventData;

/// <summary><c>event.changed</c>; <see cref="ChangedBy"/> is the actor's user id or <c>system</c>.</summary>
public sealed record EventChangedData(Guid EventId, IReadOnlyList<string> Kinds, string ChangedBy) : EventData
{
    public bool Equals(EventChangedData? other) =>
        other is not null && EventId == other.EventId && ChangedBy == other.ChangedBy && Kinds.SequenceEqual(other.Kinds);

    public override int GetHashCode() => HashCode.Combine(EventId, ChangedBy, Kinds.Count);
}

/// <summary>What an envelope carries when its body could not be read.</summary>
public sealed record UnsupportedData : EventData
{
    public static UnsupportedData Instance { get; } = new();
}
