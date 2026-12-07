using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Messaging;
using Acme.Ticketing.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Messaging;

/// <summary>
/// Turns the domain events entities raised into outbox rows in the same save, so a change and its event commit or fail together (research
/// R113, FR-1202). Registered after the audit interceptor and after tenant stamping, so an inserted entity already has its tenant. The
/// tenant comes from the entity, the actor from <see cref="ICurrentUser"/> (<c>system</c> outside a request) and the correlation ID from
/// <see cref="ICorrelationContext"/>. While <c>Messaging:Enabled</c> is false it only forgets the pending events: no row is written and no
/// table is touched. <c>messaging.events.recorded</c> is counted after the save succeeds.
/// </summary>
public sealed class OutboxInterceptor(
    ICurrentUser currentUser,
    ICorrelationContext correlation,
    ITenantContext tenantContext,
    IOptions<MessagingOptions> options,
    MessagingTelemetry telemetry) : SaveChangesInterceptor
{
    private readonly List<string> _recorded = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Apply(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Apply(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        CountRecorded();
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        CountRecorded();
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => _recorded.Clear();

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _recorded.Clear();
        return Task.CompletedTask;
    }

    private void Apply(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();
        var enabled = options.Value.Enabled;
        var rows = new List<OutboxMessage>();
        foreach (var entry in context.ChangeTracker.Entries<IRaisesDomainEvents>().Where(e => e.State != EntityState.Detached).ToList())
        {
            var source = entry.Entity;
            if (source.PendingDomainEvents.Count == 0)
            {
                continue;
            }

            if (enabled)
            {
                var tenantId = TenantOf(source);
                foreach (var pending in source.PendingDomainEvents)
                {
                    // An event with no organizer cannot be handled by anyone; it is dropped rather than failing the business change.
                    if (tenantId != Guid.Empty)
                    {
                        rows.Add(ToRow(pending, tenantId));
                    }
                }
            }

            source.ClearPendingDomainEvents();
        }

        if (rows.Count > 0)
        {
            context.AddRange(rows);
            _recorded.AddRange(rows.Select(r => r.Type));
        }
    }

    private Guid TenantOf(IRaisesDomainEvents source)
    {
        if (source is ITenantOwned { TenantId: var owned } && owned != Guid.Empty)
        {
            return owned;
        }

        return tenantContext.HasTenant ? tenantContext.TenantId : Guid.Empty;
    }

    private OutboxMessage ToRow(Domain.DomainEvents.DomainEvent pending, Guid tenantId)
    {
        var id = Guid.CreateVersion7();
        var correlationId = correlation.CorrelationId;
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            correlationId = id.ToString("N");
        }
        else if (correlationId.Length > OutboxMessage.CorrelationIdMaxLength)
        {
            correlationId = correlationId[..OutboxMessage.CorrelationIdMaxLength];
        }

        var envelope = EnvelopeSerializer.FromDomainEvent(pending with { TenantId = tenantId }, id, correlationId, currentUser.UserId);
        return new OutboxMessage
        {
            Id = id,
            TenantId = tenantId,
            Type = envelope.Type,
            Version = envelope.Version,
            OccurredAt = Entity.UtcMicroseconds(envelope.OccurredAt),
            CorrelationId = correlationId,
            Payload = EnvelopeSerializer.SerializeData(envelope.Data),
        };
    }

    private void CountRecorded()
    {
        foreach (var type in _recorded)
        {
            telemetry.RecordRecorded(type);
        }

        _recorded.Clear();
    }
}
