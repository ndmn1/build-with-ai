using System.Reflection;
using System.Text.Json;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Domain.DomainEvents;

namespace Acme.Ticketing.UnitTests.Application.Messaging;

/// <summary>Contracts/events.md "Envelope", "Types and data", "Compatibility" (FR-1204).</summary>
public sealed class EnvelopeSerializerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-7111-8111-111111111111");
    private static readonly Guid Order = Guid.Parse("22222222-2222-7222-8222-222222222222");
    private static readonly Guid EventId = Guid.Parse("33333333-3333-7333-8333-333333333333");
    private static readonly Guid TicketType = Guid.Parse("44444444-4444-7444-8444-444444444444");
    private static readonly DateTimeOffset At = new(2026, 12, 6, 10, 30, 15, 123, TimeSpan.Zero);

    private static readonly TicketTypeQuantity[] Lines = [new(TicketType, 2)];

    public static TheoryData<string> AllTypes { get; } = new()
    {
        DomainEventTypes.TicketPurchased, DomainEventTypes.OrderPaid, DomainEventTypes.OrderCancelled, DomainEventTypes.OrderRefunded,
        DomainEventTypes.OrderExpired, DomainEventTypes.CheckInAdmitted, DomainEventTypes.EventChanged,
    };

    private static DomainEvent EventOf(string type) => (type switch
    {
        DomainEventTypes.TicketPurchased => (DomainEvent)new TicketPurchased(At, Order, EventId, Lines),
        DomainEventTypes.OrderPaid => new OrderPaid(At, Order, EventId, Lines),
        DomainEventTypes.OrderCancelled => new OrderCancelled(At, Order, EventId, Lines),
        DomainEventTypes.OrderRefunded => new OrderRefunded(At, Order, EventId, Lines),
        DomainEventTypes.OrderExpired => new OrderExpired(At, Order, EventId, Lines),
        DomainEventTypes.CheckInAdmitted => new CheckInAdmitted(At, EventId, Guid.Parse("55555555-5555-7555-8555-555555555555"), TicketType),
        _ => new EventChanged(At, EventId, ["price", "capacity"]) { ChangedBy = "user-7" },
    }) with
    {
        TenantId = Tenant,
    };

    private static MessageEnvelope EnvelopeOf(string type, string? actor = "user-7") =>
        EnvelopeSerializer.FromDomainEvent(EventOf(type), Guid.Parse("66666666-6666-7666-8666-666666666666"), "corr-1", actor);

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void Every_type_round_trips(string type)
    {
        var envelope = EnvelopeOf(type);

        var read = EnvelopeSerializer.Read(EnvelopeSerializer.Serialize(envelope));

        read.IsSupported.ShouldBeTrue();
        read.MessageId.ShouldBe(envelope.MessageId);
        read.CorrelationId.ShouldBe("corr-1");
        read.Type.ShouldBe(type);
        read.Version.ShouldBe(1);
        read.OccurredAt.ShouldBe(At);
        read.TenantId.ShouldBe(Tenant);
        read.Data.ShouldBe(envelope.Data);
    }

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void Fields_are_camel_case(string type)
    {
        using var document = JsonDocument.Parse(EnvelopeSerializer.Serialize(EnvelopeOf(type)));

        var names = document.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        names.ShouldBe(["messageId", "correlationId", "type", "version", "occurredAt", "tenantId", "data"], ignoreOrder: true);
        foreach (var property in document.RootElement.GetProperty("data").EnumerateObject())
        {
            char.IsLower(property.Name[0]).ShouldBeTrue(property.Name);
        }
    }

    [Fact]
    public void The_data_of_each_type_has_the_documented_shape()
    {
        Data("order.paid").GetProperty("ticketTypes")[0].GetProperty("quantity").GetInt32().ShouldBe(2);
        Data("order.paid").GetProperty("orderId").GetGuid().ShouldBe(Order);
        Data("order.paid").GetProperty("eventId").GetGuid().ShouldBe(EventId);
        Data("checkin.admitted").EnumerateObject().Select(p => p.Name).ShouldBe(["eventId", "ticketId", "ticketTypeId"], ignoreOrder: true);
        Data("event.changed").EnumerateObject().Select(p => p.Name).ShouldBe(["eventId", "kinds", "changedBy"], ignoreOrder: true);
        Data("event.changed").GetProperty("changedBy").GetString().ShouldBe("user-7");

        static JsonElement Data(string type) => JsonDocument.Parse(EnvelopeSerializer.SerializeData(EnvelopeOf(type).Data)).RootElement;
    }

    [Fact]
    public void The_changed_by_is_system_when_there_is_no_actor()
    {
        var envelope = EnvelopeSerializer.FromDomainEvent(new EventChanged(At, EventId, ["title"]) { TenantId = Tenant }, Guid.CreateVersion7(), "c", actor: null);

        ((EventChangedData)envelope.Data).ChangedBy.ShouldBe("system");
    }

    [Fact]
    public void The_stored_payload_round_trips_by_type_and_version()
    {
        var envelope = EnvelopeOf("order.paid");

        EnvelopeSerializer.ReadData("order.paid", 1, EnvelopeSerializer.SerializeData(envelope.Data)).ShouldBe(envelope.Data);
        EnvelopeSerializer.ReadData("order.paid", 99, "{}").ShouldBeOfType<UnsupportedData>();
        EnvelopeSerializer.ReadData("order.unknown", 1, "{}").ShouldBeOfType<UnsupportedData>();
    }

    [Fact]
    public void A_body_over_8_kb_is_refused()
    {
        var many = Enumerable.Range(0, 400).Select(_ => new TicketTypeQuantity(Guid.NewGuid(), 1)).ToArray();
        var envelope = EnvelopeSerializer.FromDomainEvent(new OrderPaid(At, Order, EventId, many) { TenantId = Tenant }, Guid.CreateVersion7(), "c", null);

        Should.Throw<EnvelopeTooLargeException>(() => EnvelopeSerializer.Serialize(envelope));
        Should.Throw<EnvelopeTooLargeException>(() => EnvelopeSerializer.SerializeData(envelope.Data));
        EnvelopeSerializer.MaxBytes.ShouldBe(8192);
    }

    [Fact]
    public void An_unknown_version_is_an_unsupported_result_not_an_exception()
    {
        var json = EnvelopeSerializer.Serialize(EnvelopeOf("order.paid")).Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal);

        var read = EnvelopeSerializer.Read(json);

        read.IsSupported.ShouldBeFalse();
        read.UnsupportedReason.ShouldNotBeNullOrEmpty();
        read.MessageId.ShouldBe(Guid.Parse("66666666-6666-7666-8666-666666666666"));
        read.TenantId.ShouldBe(Tenant);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"messageId\":\"x\"}")]
    [InlineData("{\"messageId\":\"66666666-6666-7666-8666-666666666666\",\"type\":\"order.paid\",\"version\":1,\"tenantId\":\"11111111-1111-7111-8111-111111111111\",\"occurredAt\":\"2026-12-06T10:00:00Z\",\"data\":\"oops\"}")]
    [InlineData("{\"messageId\":\"66666666-6666-7666-8666-666666666666\",\"type\":\"mystery\",\"version\":1,\"tenantId\":\"11111111-1111-7111-8111-111111111111\",\"occurredAt\":\"2026-12-06T10:00:00Z\",\"data\":{}}")]
    public void An_unreadable_body_is_an_unsupported_result_not_an_exception(string json)
    {
        var read = EnvelopeSerializer.Read(json);

        read.IsSupported.ShouldBeFalse();
        read.UnsupportedReason.ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public void Bytes_are_read_like_text()
    {
        var envelope = EnvelopeOf("checkin.admitted");

        EnvelopeSerializer.Read(System.Text.Encoding.UTF8.GetBytes(EnvelopeSerializer.Serialize(envelope))).Data.ShouldBe(envelope.Data);
        EnvelopeSerializer.Read(ReadOnlySpan<byte>.Empty).IsSupported.ShouldBeFalse();
    }

    [Fact]
    public void An_extra_optional_field_in_data_or_envelope_is_ignored()
    {
        var envelope = EnvelopeOf("order.paid");
        var json = EnvelopeSerializer.Serialize(envelope)
            .Replace("\"data\":{", "\"data\":{\"futureField\":{\"a\":1},", StringComparison.Ordinal)
            .Replace("{\"messageId\"", "{\"extra\":true,\"messageId\"", StringComparison.Ordinal);

        var read = EnvelopeSerializer.Read(json);

        read.IsSupported.ShouldBeTrue();
        read.Data.ShouldBe(envelope.Data);
    }

    [Fact]
    public void No_serialized_type_has_a_field_for_a_name_email_phone_ticket_code_or_amount()
    {
        string[] forbidden = ["name", "email", "phone", "code", "amount", "price", "payment"];
        var types = typeof(MessageEnvelope).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(MessageEnvelope).Namespace && (typeof(EventData).IsAssignableFrom(t) || t == typeof(MessageEnvelope)))
            .Append(typeof(TicketTypeQuantity))
            .ToList();
        types.ShouldContain(typeof(OrderEventData));

        foreach (var type in types)
        {
            foreach (var member in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                forbidden.ShouldNotContain(f => member.Name.Contains(f, StringComparison.OrdinalIgnoreCase), $"{type.Name}.{member.Name}");
            }
        }
    }
}
