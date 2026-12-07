using System.Diagnostics.CodeAnalysis;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Domain.TicketTypes;
using Acme.Ticketing.Domain.Venues;

namespace Acme.Ticketing.Domain.Events;

/// <summary>
/// An event an organizer sells tickets for, and the aggregate root of its ticket types (research R39).
/// Created only through <see cref="Create"/> and changed only through <see cref="Update"/> and the ticket type
/// methods, which enforce the rules in data-model.md "Domain behaviour", "Changes to Event" and "Aggregate rules".
/// Tenant, audit, version and deletion fields are written by persistence only. Every create, update and delete is
/// audited (<see cref="IAuditable"/>). Adding, changing or removing a ticket type leaves the event's own fields,
/// version and stamps untouched (FR-213).
/// </summary>
[SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Event is the domain term (data-model.md); the code base is C# only.")]
public sealed class Event : Entity, ITenantOwned, ISoftDeletable, IAuditable, IRaisesDomainEvents
{
    public const string ItemType = "event";

    public const int TitleMaxLength = 200;

    public const int DescriptionMaxLength = 4000;

    /// <summary>The most ticket types one event can have (FR-213).</summary>
    public const int MaxTicketTypes = 50;

    public const string EndedMessage = "The event has ended; its ticket types can't be changed.";

    public const string DuplicateTicketTypeNameMessage = "This event already has a ticket type with this name.";

    public const string SoldCurrencyMessage = "Tickets of this type have been sold; the currency can't change.";

    public const string SoldDeleteMessage = "Tickets of this type have been sold; it can't be deleted.";

    private readonly List<TicketType> _ticketTypes = [];
    private readonly List<DomainEvent> _pendingDomainEvents = [];

    private Event()
    {
    }

    public Guid TenantId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public DateTimeOffset StartsAt { get; private set; }

    public DateTimeOffset EndsAt { get; private set; }

    /// <summary>The venue the event takes place at, or <see langword="null"/> when none is set (FR-208).</summary>
    public Guid? VenueId { get; private set; }

    /// <summary>The venue, when it was loaded with the event. Needed by every capacity rule.</summary>
    public Venue? Venue { get; private set; }

    /// <summary>The event's ticket types; loaded only for changes (research R39).</summary>
    public IReadOnlyCollection<TicketType> TicketTypes => _ticketTypes.AsReadOnly();

    /// <summary>The sum of the ticket types' quantities. Valid only when the ticket types are loaded.</summary>
    public long TicketsOffered => _ticketTypes.Sum(t => (long)t.Quantity);

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public string? DeletedBy { get; private set; }

    string IAuditable.AuditItemType => ItemType;

    IReadOnlyList<DomainEvent> IRaisesDomainEvents.PendingDomainEvents => _pendingDomainEvents.AsReadOnly();

    void IRaisesDomainEvents.ClearPendingDomainEvents() => _pendingDomainEvents.Clear();

    /// <summary>
    /// Creates an event, at <paramref name="venue"/> when one is given. The start may not be before
    /// <paramref name="now"/>. A new event has no ticket types, so any venue fits.
    /// </summary>
    public static Event Create(string title, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt, Venue? venue, DateTimeOffset now)
    {
        var start = UtcMicroseconds(startsAt);
        if (start < UtcMicroseconds(now))
        {
            throw new DomainValidationException(Fields.StartsAt, "Start must not be in the past.");
        }

        var created = new Event();
        created.Apply(Validate(title, description, start, endsAt), venue);
        return created;
    }

    /// <summary>
    /// Replaces every editable field, including the venue (<see langword="null"/> removes it). The start may stay at
    /// its stored value even if that is now in the past (the event already started); a different start may not be
    /// before <paramref name="now"/>. The new venue must hold the tickets the event offers (FR-210), and the new end
    /// must not cut off a ticket type's sales period (FR-217); both need the ticket types loaded. Nothing changes if
    /// a rule is broken.
    /// </summary>
    public void Update(string title, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt, Venue? venue, DateTimeOffset now)
    {
        var start = UtcMicroseconds(startsAt);
        if (start != StartsAt && start < UtcMicroseconds(now))
        {
            throw new DomainValidationException(Fields.StartsAt, "Start must not be moved into the past.");
        }

        var values = Validate(title, description, start, endsAt);

        if (venue is not null && TicketsOffered > venue.Capacity)
        {
            throw new DomainValidationException(
                Fields.VenueId,
                $"The event offers {TicketsOffered} tickets but the venue holds {venue.Capacity}.");
        }

        foreach (var ticketType in _ticketTypes)
        {
            if (ticketType.SalesEndsAt is { } salesEnd && salesEnd > values.EndsAt)
            {
                throw new DomainValidationException(
                    Fields.EndsAt,
                    $"End can't be before the sales end of ticket type '{ticketType.Name}'.");
            }

            if (ticketType.SalesEndsAt is null && ticketType.SalesStartsAt is { } salesStart && salesStart >= values.EndsAt)
            {
                throw new DomainValidationException(
                    Fields.EndsAt,
                    $"End must be after the sales start of ticket type '{ticketType.Name}'.");
            }
        }

        List<string> kinds = [];
        if (!string.Equals(Title, values.Title, StringComparison.Ordinal))
        {
            kinds.Add(EventChangeKind.Title);
        }

        if (StartsAt != values.StartsAt || EndsAt != values.EndsAt)
        {
            kinds.Add(EventChangeKind.Dates);
        }

        if (VenueId != venue?.Id)
        {
            kinds.Add(EventChangeKind.Venue);
        }

        Apply(values, venue);
        if (kinds.Count > 0)
        {
            _pendingDomainEvents.Add(new EventChanged(UtcMicroseconds(now), Id, EventChangeKind.Order(kinds)));
        }
    }

    /// <summary>
    /// Adds a ticket type after checking data-model.md "Aggregate rules" #1–#7 in order (the first failure wins).
    /// A name already used in this event throws <see cref="DomainConflictException"/>; every other rule throws
    /// <see cref="DomainValidationException"/>. The ticket types and, when set, the venue must be loaded.
    /// </summary>
    public TicketType AddTicketType(
        string name,
        string? description,
        decimal price,
        string currency,
        int quantity,
        DateTimeOffset? salesStartsAt,
        DateTimeOffset? salesEndsAt,
        DateTimeOffset now)
    {
        EnsureNotEnded(now);
        var values = TicketType.Validate(name, description, price, currency, quantity, salesStartsAt, salesEndsAt);
        if (_ticketTypes.Count >= MaxTicketTypes)
        {
            throw new DomainValidationException(Fields.EventId, $"An event can have at most {MaxTicketTypes} ticket types.");
        }

        CheckEventRules(values, editing: null);

        var created = TicketType.Create(Id, values);
        _ticketTypes.Add(created);
        return created;
    }

    /// <summary>
    /// Replaces every field of one ticket type, with the same rules as <see cref="AddTicketType"/> except the limit;
    /// the edited ticket type's current quantity and name don't count against it. With <paramref name="soldOrHeld"/>
    /// tickets sold or held, the quantity can't go below that number and the currency can't change (FR-321). Returns
    /// <see langword="null"/> when the event has no ticket type <paramref name="ticketTypeId"/>.
    /// </summary>
    public TicketType? UpdateTicketType(
        Guid ticketTypeId,
        string name,
        string? description,
        decimal price,
        string currency,
        int quantity,
        DateTimeOffset? salesStartsAt,
        DateTimeOffset? salesEndsAt,
        DateTimeOffset now,
        int soldOrHeld = 0)
    {
        var existing = _ticketTypes.Find(t => t.Id == ticketTypeId);
        if (existing is null)
        {
            return null;
        }

        EnsureNotEnded(now);
        var values = TicketType.Validate(name, description, price, currency, quantity, salesStartsAt, salesEndsAt);
        if (values.Quantity < soldOrHeld)
        {
            throw new DomainValidationException(
                TicketType.Fields.Quantity,
                $"{soldOrHeld} tickets of this type have been sold or are held; the quantity can't be lower.");
        }

        if (soldOrHeld > 0 && !string.Equals(values.Currency, existing.Currency, StringComparison.Ordinal))
        {
            throw new DomainValidationException(TicketType.Fields.Currency, SoldCurrencyMessage);
        }

        CheckEventRules(values, editing: existing);

        existing.ApplyChange(values, now);
        return existing;
    }

    /// <summary>
    /// Removes one ticket type, unless the event has ended or <paramref name="soldOrHeld"/> of its tickets are sold or
    /// held (FR-321). Returns <see langword="false"/> when the event has no ticket type <paramref name="ticketTypeId"/>.
    /// Persistence deletes the removed ticket type; the order lines that named it keep its name and price.
    /// </summary>
    public bool RemoveTicketType(Guid ticketTypeId, DateTimeOffset now, int soldOrHeld = 0)
    {
        var existing = _ticketTypes.Find(t => t.Id == ticketTypeId);
        if (existing is null)
        {
            return false;
        }

        EnsureNotEnded(now);
        if (soldOrHeld > 0)
        {
            throw new DomainValidationException(Fields.Id, SoldDeleteMessage);
        }

        _ticketTypes.Remove(existing);
        return true;
    }

    private void EnsureNotEnded(DateTimeOffset now)
    {
        if (EndsAt <= UtcMicroseconds(now))
        {
            throw new DomainValidationException(Fields.EventId, EndedMessage);
        }
    }

    /// <summary>Aggregate rules #4–#7 against the other ticket types (all of them when <paramref name="editing"/> is null).</summary>
    private void CheckEventRules(TicketTypeValues values, TicketType? editing)
    {
        var others = _ticketTypes.Where(t => !ReferenceEquals(t, editing)).ToList();

        if (others.Count > 0 && !string.Equals(others[0].Currency, values.Currency, StringComparison.Ordinal))
        {
            throw new DomainValidationException(TicketType.Fields.Currency, $"All ticket types of this event use {others[0].Currency}.");
        }

        if (values.SalesEndsAt is { } salesEnd && salesEnd > EndsAt)
        {
            throw new DomainValidationException(TicketType.Fields.SalesEndsAt, "Sales end can't be after the event ends.");
        }

        if (values.SalesEndsAt is null && values.SalesStartsAt is { } salesStart && salesStart >= EndsAt)
        {
            throw new DomainValidationException(TicketType.Fields.SalesStartsAt, "Sales start must be before the event ends.");
        }

        if (others.Exists(t => string.Equals(t.Name, values.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainConflictException(DuplicateTicketTypeNameMessage);
        }

        if (VenueId is not null && Venue is null)
        {
            throw new InvalidOperationException("The event's venue must be loaded before its ticket types are changed.");
        }

        if (Venue is not null)
        {
            var offered = others.Sum(t => (long)t.Quantity);
            var total = offered + values.Quantity;
            if (total > Venue.Capacity)
            {
                throw new DomainValidationException(
                    TicketType.Fields.Quantity,
                    $"The venue holds {Venue.Capacity} tickets and this event already offers {offered}; this change would offer {total}.");
            }
        }
    }

    private void Apply(EventValues values, Venue? venue)
    {
        Title = values.Title;
        Description = values.Description;
        StartsAt = values.StartsAt;
        EndsAt = values.EndsAt;
        Venue = venue;
        VenueId = venue?.Id;
    }

    private static EventValues Validate(string title, string? description, DateTimeOffset startsAt, DateTimeOffset endsAt)
    {
        var trimmedTitle = title?.Trim();
        if (string.IsNullOrEmpty(trimmedTitle))
        {
            throw new DomainValidationException(Fields.Title, "Title is required.");
        }

        if (trimmedTitle.Length > TitleMaxLength)
        {
            throw new DomainValidationException(Fields.Title, $"Title must be at most {TitleMaxLength} characters.");
        }

        if (description?.Length > DescriptionMaxLength)
        {
            throw new DomainValidationException(Fields.Description, $"Description must be at most {DescriptionMaxLength} characters.");
        }

        var start = UtcMicroseconds(startsAt);
        var end = UtcMicroseconds(endsAt);
        if (end <= start)
        {
            throw new DomainValidationException(Fields.EndsAt, "End must be after start.");
        }

        return new EventValues(trimmedTitle, string.IsNullOrWhiteSpace(description) ? null : description, start, end);
    }

    private sealed record EventValues(string Title, string? Description, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

    /// <summary>camelCase field names, matching the API's error keys.</summary>
    public static class Fields
    {
        public const string Title = "title";
        public const string Description = "description";
        public const string StartsAt = "startsAt";
        public const string EndsAt = "endsAt";
        public const string VenueId = "venueId";
        public const string EventId = "eventId";
        public const string Id = "id";
    }
}
