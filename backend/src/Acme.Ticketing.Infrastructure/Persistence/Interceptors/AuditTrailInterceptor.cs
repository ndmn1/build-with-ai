using System.Globalization;
using System.Text.Json;
using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Acme.Ticketing.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Adds one <see cref="AuditRecord"/> per created, updated or deleted <see cref="IAuditable"/> entity to the same
/// save, so the change and its record commit or fail together in one transaction (SEC-07, FR-114, FR-115;
/// research R29). Registered first, before soft delete turns a delete into an update and before tenant and
/// version stamping, which then stamp the new records like any other insert. It also refuses any update or
/// delete of an audit record before SQL is sent, in front of the database triggers (FR-116, research R30). Entities that
/// implement <see cref="IRecordsAuditEvents"/> get one record per pending entry instead (feature 004 research R64).
/// </summary>
public sealed class AuditTrailInterceptor(ICurrentUser currentUser, TimeProvider clock, ICorrelationContext correlation)
    : SaveChangesInterceptor
{
    public const string AppendOnlyMessage = "Audit records are append-only: they can't be updated or deleted.";

    /// <summary>Written by persistence, not by the user, so never part of an update's changes.</summary>
    private static readonly HashSet<string> PersistenceManagedFields = new(StringComparer.Ordinal)
    {
        nameof(Entity.Id),
        nameof(ITenantOwned.TenantId),
        nameof(Entity.Version),
        nameof(Entity.CreatedAt),
        nameof(Entity.CreatedBy),
        nameof(Entity.UpdatedAt),
        nameof(Entity.UpdatedBy),
        nameof(ISoftDeletable.IsDeleted),
        nameof(ISoftDeletable.DeletedAt),
        nameof(ISoftDeletable.DeletedBy),
    };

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

    private void Apply(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();

        if (context.ChangeTracker.Entries<AuditRecord>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException(AppendOnlyMessage);
        }

        var records = new List<AuditRecord>();
        foreach (var entry in context.ChangeTracker.Entries<IAuditable>())
        {
            var record = entry.State switch
            {
                EntityState.Added => Record(entry, "created", []),
                EntityState.Modified => Record(entry, "updated", ChangesOf(entry)),
                EntityState.Deleted => Record(entry, "deleted", []),
                _ => null,
            };
            if (record is not null)
            {
                records.Add(record);
            }
        }

        // Entities that name their own audited actions (feature 004 research R64): one record per pending entry, in the
        // same save, with the system as actor where the entry says so (order.expired, order.charge-reversed).
        foreach (var entry in context.ChangeTracker.Entries<IRecordsAuditEvents>().Where(e => e.State != EntityState.Detached))
        {
            var source = entry.Entity;
            var itemId = (Guid)entry.Property(nameof(Entity.Id)).CurrentValue!;
            foreach (var pending in source.PendingAuditEntries)
            {
                records.Add(AuditRecord.Create(
                    pending.BySystem ? CurrentUser.SystemUserId : currentUser.UserId,
                    pending.BySystem ? null : currentUser.DisplayName,
                    pending.Action,
                    source.AuditItemType,
                    itemId,
                    clock.GetUtcNow(),
                    correlation.CorrelationId,
                    pending.Changes));
            }

            source.ClearPendingAuditEntries();
        }

        context.AddRange(records);
    }


    private AuditRecord Record(EntityEntry<IAuditable> entry, string verb, IReadOnlyList<AuditChange> changes)
    {
        var itemType = entry.Entity.AuditItemType;
        return AuditRecord.Create(
            currentUser.UserId,
            currentUser.DisplayName,
            $"{itemType}.{verb}",
            itemType,
            (Guid)entry.Property(nameof(Entity.Id)).CurrentValue!,
            clock.GetUtcNow(),
            correlation.CorrelationId,
            changes);
    }

    /// <summary>
    /// Every user-editable property whose stored value differs from its new value, in the API's field names
    /// and text form. An update that changes nothing gets an empty list (spec edge case).
    /// </summary>
    private static List<AuditChange> ChangesOf(EntityEntry<IAuditable> entry) =>
    [
        .. entry.Properties
            .Where(p => !p.Metadata.IsShadowProperty() && !PersistenceManagedFields.Contains(p.Metadata.Name))
            .Select(p => (p.Metadata.Name, Old: ApiText(p.OriginalValue), New: ApiText(p.CurrentValue)))
            .Where(p => !string.Equals(p.Old, p.New, StringComparison.Ordinal))
            .Select(p => new AuditChange(JsonNamingPolicy.CamelCase.ConvertName(p.Name), p.Old, p.New)),
    ];

    /// <summary>The value as the API writes it: UTC microsecond timestamps, invariant numbers, null as null.</summary>
    private static string? ApiText(object? value) => value switch
    {
        null => null,
        string text => text,
        DateTimeOffset timestamp => Entity.UtcMicroseconds(timestamp).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false",
        Enum enumValue => JsonNamingPolicy.CamelCase.ConvertName(enumValue.ToString()),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}
