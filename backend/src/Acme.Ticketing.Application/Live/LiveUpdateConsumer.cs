using System.Text.Json;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Domain.DomainEvents;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Live;

/// <summary>
/// The <c>live-updates</c> consumer (research R130, contracts/live-hub.md). One shared queue, so one copy handles each event. It reads
/// the figures now (live, never from the cache, R137), builds one to three updates that hold identifiers and counts only (FR-1225), and
/// hands them to the <see cref="LiveCoalescer"/>, which sends them without making this step wait for any subscriber. An update larger than
/// <c>Live:MaxUpdateBytes</c> is replaced by a <c>resync</c>. An update for an organizer that is no longer active is dropped.
/// </summary>
public sealed class LiveUpdateConsumer(
    ILiveFigures figures,
    LiveCoalescer coalescer,
    IOrganizerDirectory organizers,
    IOptions<LiveOptions> options,
    LiveTelemetry telemetry,
    TimeProvider clock) : IDomainEventConsumer, IToggledConsumer
{
    public const string ConsumerName = "live-updates";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>False while <c>Live:Enabled</c> is false: the host does not subscribe this consumer then.</summary>
    public bool IsEnabled => options.Value.Enabled;

    public string Name => ConsumerName;

    public IReadOnlyList<string> Types { get; } =
    [
        DomainEventTypes.TicketPurchased, DomainEventTypes.OrderPaid, DomainEventTypes.OrderCancelled, DomainEventTypes.OrderRefunded,
        DomainEventTypes.OrderExpired, DomainEventTypes.CheckInAdmitted, DomainEventTypes.EventChanged,
    ];

    public async Task HandleAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!await organizers.IsActiveAsync(envelope.TenantId, cancellationToken))
        {
            telemetry.RecordDropped("organizer-inactive");
            return;
        }

        switch (envelope.Data)
        {
            case OrderEventData order when envelope.Type == DomainEventTypes.TicketPurchased:
                await AvailabilityAsync(envelope.TenantId, order.EventId, [.. order.TicketTypes.Select(t => t.TicketTypeId).Distinct()], cancellationToken);
                break;
            case OrderEventData order when ChangeOf(envelope.Type) is { } change:
                await AvailabilityAsync(envelope.TenantId, order.EventId, [.. order.TicketTypes.Select(t => t.TicketTypeId).Distinct()], cancellationToken);
                Emit(new LiveUpdate(
                    envelope.TenantId,
                    LiveKinds.Orders,
                    order.EventId,
                    null,
                    new OrdersPayload(order.EventId, clock.GetUtcNow(), order.OrderId, change, order.TicketTypes.Sum(t => t.Quantity))));
                break;
            case CheckInEventData checkIn:
                var admitted = await figures.GetAdmittedAsync(checkIn.EventId, cancellationToken);
                Emit(new LiveUpdate(envelope.TenantId, LiveKinds.CheckIns, checkIn.EventId, null, new CheckInsPayload(checkIn.EventId, clock.GetUtcNow(), admitted)));
                break;
            case EventChangedData changed:
                Emit(new LiveUpdate(
                    envelope.TenantId,
                    LiveKinds.EventChanges,
                    changed.EventId,
                    null,
                    new EventChangesPayload(changed.EventId, clock.GetUtcNow(), EventChangeKind.Order(changed.Kinds))));
                if (changed.Kinds.Contains(EventChangeKind.Price) || changed.Kinds.Contains(EventChangeKind.Capacity))
                {
                    await AvailabilityAsync(envelope.TenantId, changed.EventId, null, cancellationToken);
                }

                break;
            default:
                break;
        }
    }

    private static string? ChangeOf(string type) => type switch
    {
        DomainEventTypes.OrderPaid => "paid",
        DomainEventTypes.OrderCancelled => "cancelled",
        DomainEventTypes.OrderRefunded => "refunded",
        DomainEventTypes.OrderExpired => "expired",
        _ => null,
    };

    private async Task AvailabilityAsync(Guid tenantId, Guid eventId, IReadOnlyCollection<Guid>? ticketTypeIds, CancellationToken cancellationToken)
    {
        var asOf = clock.GetUtcNow();
        foreach (var figure in await figures.GetAvailabilityAsync(eventId, ticketTypeIds, cancellationToken))
        {
            Emit(new LiveUpdate(tenantId, LiveKinds.Availability, eventId, figure.TicketTypeId, new AvailabilityPayload(eventId, asOf, [figure])));
        }
    }

    private void Emit(LiveUpdate update)
    {
        if (JsonSerializer.SerializeToUtf8Bytes(update.Payload, update.Payload.GetType(), Json).Length > options.Value.MaxUpdateBytes)
        {
            telemetry.RecordDropped("too-large");
            coalescer.OweResync(update.TenantId);
            return;
        }

        coalescer.Submit(update);
    }
}
