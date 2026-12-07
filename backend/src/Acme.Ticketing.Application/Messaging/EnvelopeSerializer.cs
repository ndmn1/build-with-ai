using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Acme.Ticketing.Domain.DomainEvents;

namespace Acme.Ticketing.Application.Messaging;

/// <summary>
/// Writes and reads envelopes (contracts/events.md). JSON, UTF-8, camelCase, at most <see cref="MaxBytes"/>. Reading never throws:
/// an unknown version or type and a damaged body come back as an envelope with <see cref="MessageEnvelope.UnsupportedReason"/> set.
/// Adding an optional field to <c>data</c> is not a version change; there is one reader per version.
/// </summary>
public static class EnvelopeSerializer
{
    public const int MaxBytes = 8192;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
    };

    private static readonly Dictionary<int, Func<string, JsonElement, EventData?>> Readers =
        new Dictionary<int, Func<string, JsonElement, EventData?>> { [1] = ReadVersion1 };

    /// <summary>The envelope for an event an entity raised. <paramref name="actor"/> is the user id, or <see langword="null"/> for the system.</summary>
    public static MessageEnvelope FromDomainEvent(DomainEvent domainEvent, Guid messageId, string? correlationId, string? actor)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        EventData data = domainEvent switch
        {
            OrderDomainEvent order => new OrderEventData(order.OrderId, order.EventId, order.TicketTypes),
            CheckInAdmitted checkIn => new CheckInEventData(checkIn.EventId, checkIn.TicketId, checkIn.TicketTypeId),
            EventChanged changed => new EventChangedData(changed.EventId, changed.Kinds, changed.ChangedBy ?? actor ?? "system"),
            _ => throw new ArgumentException($"Unknown domain event {domainEvent.GetType().Name}.", nameof(domainEvent)),
        };
        return new MessageEnvelope(messageId, correlationId, domainEvent.Type, MessageEnvelope.CurrentVersion, domainEvent.OccurredAt, domainEvent.TenantId, data);
    }

    /// <summary>The JSON of <c>data</c> only: the outbox payload column.</summary>
    public static string SerializeData(EventData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Limit(JsonSerializer.Serialize(data, data.GetType(), Options));
    }

    public static string Serialize(MessageEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var body = new
        {
            messageId = envelope.MessageId,
            correlationId = envelope.CorrelationId,
            type = envelope.Type,
            version = envelope.Version,
            occurredAt = envelope.OccurredAt,
            tenantId = envelope.TenantId,
            data = (object)envelope.Data,
        };
        return Limit(JsonSerializer.Serialize(body, Options));
    }

    public static MessageEnvelope Read(ReadOnlySpan<byte> utf8) => Read(Encoding.UTF8.GetString(utf8));

    public static MessageEnvelope Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Bad("empty body");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Bad("body is not an object");
            }

            if (!TryGuid(root, "messageId", out var messageId))
            {
                return Bad("messageId missing or invalid");
            }

            var type = root.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String ? typeElement.GetString() ?? string.Empty : string.Empty;
            var version = root.TryGetProperty("version", out var versionElement) && versionElement.TryGetInt32(out var v) ? v : 0;
            _ = TryGuid(root, "tenantId", out var tenantId);
            if (type.Length == 0 || tenantId == Guid.Empty)
            {
                return MessageEnvelope.Unsupported(messageId, type, version, tenantId, "type or tenantId missing or invalid");
            }

            if (!root.TryGetProperty("occurredAt", out var occurredElement) || !occurredElement.TryGetDateTimeOffset(out var occurredAt))
            {
                return MessageEnvelope.Unsupported(messageId, type, version, tenantId, "occurredAt missing or invalid");
            }

            if (!root.TryGetProperty("data", out var dataElement) || dataElement.ValueKind != JsonValueKind.Object)
            {
                return MessageEnvelope.Unsupported(messageId, type, version, tenantId, "data missing or not an object");
            }

            var data = ReadDataElement(type, version, dataElement);
            if (data is null)
            {
                return MessageEnvelope.Unsupported(messageId, type, version, tenantId, $"unsupported type or version {type} v{version}");
            }

            var correlation = root.TryGetProperty("correlationId", out var correlationElement) && correlationElement.ValueKind == JsonValueKind.String ? correlationElement.GetString() : null;
            return new MessageEnvelope(messageId, correlation, type, version, occurredAt, tenantId, data);
        }
        catch (JsonException)
        {
            return Bad("body is not valid JSON");
        }
    }

    /// <summary>Reads a stored payload by type and version; <see cref="UnsupportedData"/> when it cannot be.</summary>
    public static EventData ReadData(string type, int version, string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.ValueKind == JsonValueKind.Object ? ReadDataElement(type, version, document.RootElement) ?? UnsupportedData.Instance : UnsupportedData.Instance;
        }
        catch (JsonException)
        {
            return UnsupportedData.Instance;
        }
    }

    private static EventData? ReadDataElement(string type, int version, JsonElement data) =>
        Readers.TryGetValue(version, out var reader) ? Safe(() => reader(type, data)) : null;

    private static EventData? Safe(Func<EventData?> read)
    {
        try
        {
            return read();
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static EventData? ReadVersion1(string type, JsonElement data) => type switch
    {
        DomainEventTypes.TicketPurchased or DomainEventTypes.OrderPaid or DomainEventTypes.OrderCancelled
            or DomainEventTypes.OrderRefunded or DomainEventTypes.OrderExpired => Complete(data.Deserialize<OrderEventData>(Options)),
        DomainEventTypes.CheckInAdmitted => Complete(data.Deserialize<CheckInEventData>(Options)),
        DomainEventTypes.EventChanged => Complete(data.Deserialize<EventChangedData>(Options)),
        _ => null,
    };

    private static EventData? Complete(EventData? data) => data switch
    {
        OrderEventData order when order.TicketTypes is null || order.OrderId == Guid.Empty || order.EventId == Guid.Empty => null,
        CheckInEventData checkIn when checkIn.EventId == Guid.Empty || checkIn.TicketId == Guid.Empty => null,
        EventChangedData changed when changed.Kinds is null || changed.EventId == Guid.Empty || changed.ChangedBy is null => null,
        _ => data,
    };

    private static string Limit(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes)
        {
            throw new EnvelopeTooLargeException($"The message is larger than {MaxBytes} bytes.");
        }

        return json;
    }

    private static bool TryGuid(JsonElement root, string name, out Guid value)
    {
        value = Guid.Empty;
        return root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String && element.TryGetGuid(out value);
    }

    private static MessageEnvelope Bad(string reason) => MessageEnvelope.Unsupported(Guid.Empty, string.Empty, 0, Guid.Empty, reason);
}
