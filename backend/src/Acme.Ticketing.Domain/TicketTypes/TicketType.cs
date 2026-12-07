using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Domain.DomainEvents;
using Acme.Ticketing.Domain.Reference;

namespace Acme.Ticketing.Domain.TicketTypes;

/// <summary>
/// A kind of ticket an event offers, with its price, currency, quantity and sales period (data-model.md
/// "TicketType"). It enforces its own field rules; it is created, changed and removed only through its
/// <see cref="Events.Event"/>, which enforces the rules that span the event's ticket types (research R39).
/// Hard deleted. Tenant, audit and version fields are written by persistence only; every create, update and
/// delete is audited (<see cref="IAuditable"/>).
/// </summary>
public sealed class TicketType : Entity, ITenantOwned, IAuditable, IRaisesDomainEvents
{
    public const string ItemType = "ticket-type";

    public const int NameMaxLength = 100;

    public const int DescriptionMaxLength = 1000;

    public const decimal MaxPrice = 1_000_000m;

    public const int MinQuantity = 1;

    public const int MaxQuantity = 1_000_000;

    public const string NameRequiredMessage = "Name is required.";

    public const string CurrencyMessage = "Currency must be an ISO 4217 code, for example EUR.";

    public const string PriceRangeMessage = "Price must be between 0 and 1000000.";

    public const string QuantityMessage = "Quantity must be between 1 and 1000000.";

    public const string SalesPeriodMessage = "Sales end must be after sales start.";

    private readonly List<DomainEvent> _pendingDomainEvents = [];

    private TicketType()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid EventId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    /// <summary>Exact amount, always with the currency's number of decimal places (research R43).</summary>
    public decimal Price { get; private set; }

    /// <summary>ISO 4217 code, upper-case.</summary>
    public string Currency { get; private set; } = string.Empty;

    public int Quantity { get; private set; }

    public DateTimeOffset? SalesStartsAt { get; private set; }

    public DateTimeOffset? SalesEndsAt { get; private set; }

    string IAuditable.AuditItemType => ItemType;

    IReadOnlyList<DomainEvent> IRaisesDomainEvents.PendingDomainEvents => _pendingDomainEvents.AsReadOnly();

    void IRaisesDomainEvents.ClearPendingDomainEvents() => _pendingDomainEvents.Clear();

    /// <summary>The price-decimals message for <paramref name="currency"/>, shared with the request validator.</summary>
    public static string PriceDecimalsMessage(string currency)
    {
        var units = CurrencyCodes.MinorUnitsOf(currency);
        return units == 0
            ? $"{currency} prices can't have decimal places."
            : $"{currency} prices can have at most {units} decimal place{(units == 1 ? string.Empty : "s")}.";
    }

    /// <summary>
    /// Checks every field rule (data-model.md "<c>TicketType</c> field rules") and returns the normalized values:
    /// trimmed name, blank description as <see langword="null"/>, upper-case currency, price at the currency's
    /// scale, UTC microsecond sales times. Changes nothing.
    /// </summary>
    internal static TicketTypeValues Validate(
        string name,
        string? description,
        decimal price,
        string currency,
        int quantity,
        DateTimeOffset? salesStartsAt,
        DateTimeOffset? salesEndsAt)
    {
        var trimmedName = name?.Trim();
        if (string.IsNullOrEmpty(trimmedName))
        {
            throw new DomainValidationException(Fields.Name, NameRequiredMessage);
        }

        if (trimmedName.Length > NameMaxLength)
        {
            throw new DomainValidationException(Fields.Name, $"Name must be at most {NameMaxLength} characters.");
        }

        if (description?.Length > DescriptionMaxLength)
        {
            throw new DomainValidationException(Fields.Description, $"Description must be at most {DescriptionMaxLength} characters.");
        }

        if (!CurrencyCodes.TryNormalize(currency, out var code))
        {
            throw new DomainValidationException(Fields.Currency, CurrencyMessage);
        }

        if (price is < 0 or > MaxPrice)
        {
            throw new DomainValidationException(Fields.Price, PriceRangeMessage);
        }

        if (!CurrencyCodes.HasValidScale(price, code))
        {
            throw new DomainValidationException(Fields.Price, PriceDecimalsMessage(code));
        }

        if (quantity is < MinQuantity or > MaxQuantity)
        {
            throw new DomainValidationException(Fields.Quantity, QuantityMessage);
        }

        var start = salesStartsAt is { } s ? UtcMicroseconds(s) : (DateTimeOffset?)null;
        var end = salesEndsAt is { } e ? UtcMicroseconds(e) : (DateTimeOffset?)null;
        if (start is { } from && end is { } to && to <= from)
        {
            throw new DomainValidationException(Fields.SalesEndsAt, SalesPeriodMessage);
        }

        return new TicketTypeValues(
            trimmedName,
            string.IsNullOrWhiteSpace(description) ? null : description,
            CurrencyCodes.NormalizeScale(price, code),
            code,
            quantity,
            start,
            end);
    }

    /// <summary>A new ticket type of event <paramref name="eventId"/> with already validated values.</summary>
    internal static TicketType Create(Guid eventId, TicketTypeValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var created = new TicketType { EventId = eventId };
        created.Apply(values);
        return created;
    }

    /// <summary>
    /// Replaces every editable field with already validated values and, when the price or the quantity changed, raises one
    /// <c>event.changed</c> naming those kinds (research R113). Nothing is raised when neither changed.
    /// </summary>
    internal void ApplyChange(TicketTypeValues values, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(values);
        List<string> kinds = [];
        if (Price != values.Price)
        {
            kinds.Add(EventChangeKind.Price);
        }

        if (Quantity != values.Quantity)
        {
            kinds.Add(EventChangeKind.Capacity);
        }

        Apply(values);
        if (kinds.Count > 0)
        {
            _pendingDomainEvents.Add(new EventChanged(UtcMicroseconds(now), EventId, kinds));
        }
    }

    /// <summary>Replaces every editable field with already validated values.</summary>
    internal void Apply(TicketTypeValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Name = values.Name;
        Description = values.Description;
        Price = values.Price;
        Currency = values.Currency;
        Quantity = values.Quantity;
        SalesStartsAt = values.SalesStartsAt;
        SalesEndsAt = values.SalesEndsAt;
    }

    /// <summary>camelCase field names, matching the API's error keys.</summary>
    public static class Fields
    {
        public const string Name = "name";
        public const string Description = "description";
        public const string Price = "price";
        public const string Currency = "currency";
        public const string Quantity = "quantity";
        public const string SalesStartsAt = "salesStartsAt";
        public const string SalesEndsAt = "salesEndsAt";
    }
}

/// <summary>Validated, normalized ticket type fields (<see cref="TicketType.Validate"/>).</summary>
internal sealed record TicketTypeValues(
    string Name,
    string? Description,
    decimal Price,
    string Currency,
    int Quantity,
    DateTimeOffset? SalesStartsAt,
    DateTimeOffset? SalesEndsAt);
