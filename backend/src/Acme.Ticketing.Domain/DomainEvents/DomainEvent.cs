namespace Acme.Ticketing.Domain.DomainEvents;

/// <summary>
/// Something that happened to a business entity (contracts/events.md). Carries identifiers and counts only: never a name,
/// email, phone, ticket code, money amount or payment reference. <see cref="TenantId"/> is not known while an entity
/// raises the event (persistence stamps the entity's tenant on insert), so persistence sets it from the entity when it
/// records the event.
/// </summary>
public abstract record DomainEvent(DateTimeOffset OccurredAt)
{
    /// <summary>One of <see cref="DomainEventTypes"/>.</summary>
    public abstract string Type { get; }

    /// <summary>The organizer; <see cref="Guid.Empty"/> until persistence stamps it.</summary>
    public Guid TenantId { get; init; }
}

/// <summary>One ticket type of an order and how many admissions of it.</summary>
public sealed record TicketTypeQuantity(Guid TicketTypeId, int Quantity);

/// <summary>The shape shared by the five order events.</summary>
public abstract record OrderDomainEvent(DateTimeOffset OccurredAt, Guid OrderId, Guid EventId, IReadOnlyList<TicketTypeQuantity> TicketTypes)
    : DomainEvent(OccurredAt);

public sealed record TicketPurchased(DateTimeOffset OccurredAt, Guid OrderId, Guid EventId, IReadOnlyList<TicketTypeQuantity> TicketTypes)
    : OrderDomainEvent(OccurredAt, OrderId, EventId, TicketTypes)
{
    public override string Type => DomainEventTypes.TicketPurchased;
}

public sealed record OrderPaid(DateTimeOffset OccurredAt, Guid OrderId, Guid EventId, IReadOnlyList<TicketTypeQuantity> TicketTypes)
    : OrderDomainEvent(OccurredAt, OrderId, EventId, TicketTypes)
{
    public override string Type => DomainEventTypes.OrderPaid;
}

public sealed record OrderCancelled(DateTimeOffset OccurredAt, Guid OrderId, Guid EventId, IReadOnlyList<TicketTypeQuantity> TicketTypes)
    : OrderDomainEvent(OccurredAt, OrderId, EventId, TicketTypes)
{
    public override string Type => DomainEventTypes.OrderCancelled;
}

public sealed record OrderRefunded(DateTimeOffset OccurredAt, Guid OrderId, Guid EventId, IReadOnlyList<TicketTypeQuantity> TicketTypes)
    : OrderDomainEvent(OccurredAt, OrderId, EventId, TicketTypes)
{
    public override string Type => DomainEventTypes.OrderRefunded;
}

public sealed record OrderExpired(DateTimeOffset OccurredAt, Guid OrderId, Guid EventId, IReadOnlyList<TicketTypeQuantity> TicketTypes)
    : OrderDomainEvent(OccurredAt, OrderId, EventId, TicketTypes)
{
    public override string Type => DomainEventTypes.OrderExpired;
}

/// <summary>One valid ticket was admitted. The ticket type is <see langword="null"/> only if it was deleted since.</summary>
public sealed record CheckInAdmitted(DateTimeOffset OccurredAt, Guid EventId, Guid TicketId, Guid? TicketTypeId) : DomainEvent(OccurredAt)
{
    public override string Type => DomainEventTypes.CheckInAdmitted;
}

/// <summary>
/// An event or one of its ticket types changed; <see cref="Kinds"/> lists exactly the changed ones (<see cref="EventChangeKind"/>).
/// <see cref="ChangedBy"/> is the actor's user id or <c>system</c>; the entity does not know the actor, so persistence sets it.
/// </summary>
public sealed record EventChanged(DateTimeOffset OccurredAt, Guid EventId, IReadOnlyList<string> Kinds) : DomainEvent(OccurredAt)
{
    public string? ChangedBy { get; init; }

    public override string Type => DomainEventTypes.EventChanged;
}
