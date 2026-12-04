using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.Domain.Common;
using Acme.Ticketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Idempotency;

/// <summary>
/// <see cref="IIdempotencyStore"/> on the <c>idempotency_records</c> table (research R57). The claim is one
/// <c>INSERT … ON CONFLICT DO NOTHING</c> that commits on its own, so a concurrent duplicate sees it at once and gets 409
/// instead of waiting on an uncommitted insert. An expired record or a lapsed lease is taken over by a conditional
/// <c>UPDATE</c> on the version it read, whose row count picks one winner. Every raw statement names the tenant from
/// <see cref="ITenantContext"/>, writes the id, version and stamps itself (constitution IV), and the conflicting row is read
/// back through the tenant filter (plan.md Complexity Tracking).
/// </summary>
public sealed class EfIdempotencyStore(
    TicketingDbContext dbContext,
    ITenantContext tenantContext,
    IOptions<IdempotencyOptions> options,
    TimeProvider clock) : IIdempotencyStore
{
    private const int MaxClaimAttempts = 3;

    public async Task<IdempotencyClaim> TryClaimAsync(string callerId, string key, byte[] fingerprint, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(callerId);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(fingerprint);
        var tenantId = tenantContext.TenantId;

        for (var attempt = 1; ; attempt++)
        {
            var now = Entity.UtcMicroseconds(clock.GetUtcNow());
            var lease = now.AddSeconds(options.Value.LeaseSeconds);
            var id = Guid.CreateVersion7();
            var inserted = await dbContext.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO idempotency_records
                    (id, tenant_id, caller_id, key, fingerprint, state, lease_expires_at, expires_at,
                     version, created_at, created_by, updated_at, updated_by)
                VALUES ({id}, {tenantId}, {callerId}, {key}, {fingerprint}, {IdempotencyRecord.InProgress}, {lease}, {lease},
                        1, {now}, {callerId}, {now}, {callerId})
                ON CONFLICT (tenant_id, caller_id, key) DO NOTHING
                """,
                cancellationToken);
            if (inserted == 1)
            {
                return new IdempotencyClaim.Claimed();
            }

            var existing = await dbContext.IdempotencyRecords.AsNoTracking()
                .FirstOrDefaultAsync(r => r.CallerId == callerId && r.Key == key, cancellationToken);
            if (existing is null)
            {
                // Released between the insert and the read: claim again.
                if (attempt < MaxClaimAttempts)
                {
                    continue;
                }

                return new IdempotencyClaim.InProgress();
            }

            var lapsed = existing.State == IdempotencyRecord.Completed ? existing.ExpiresAt <= now : existing.LeaseExpiresAt <= now;
            if (lapsed)
            {
                var taken = await dbContext.Database.ExecuteSqlAsync(
                    $"""
                    UPDATE idempotency_records
                    SET fingerprint = {fingerprint}, state = {IdempotencyRecord.InProgress}, lease_expires_at = {lease},
                        expires_at = {lease}, response_status = NULL, response_body = NULL, response_location = NULL,
                        version = version + 1, updated_at = {now}, updated_by = {callerId}
                    WHERE tenant_id = {tenantId} AND caller_id = {callerId} AND key = {key} AND version = {existing.Version}
                    """,
                    cancellationToken);
                return taken == 1 ? new IdempotencyClaim.Claimed() : new IdempotencyClaim.InProgress();
            }

            if (existing.State == IdempotencyRecord.InProgress)
            {
                return new IdempotencyClaim.InProgress();
            }

            return existing.Fingerprint.AsSpan().SequenceEqual(fingerprint)
                ? new IdempotencyClaim.Completed(new StoredResponse(existing.ResponseStatus ?? 0, existing.ResponseBody ?? string.Empty, existing.ResponseLocation))
                : new IdempotencyClaim.Mismatch();
        }
    }

    public async Task CompleteAsync(string callerId, string key, StoredResponse response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        var tenantId = tenantContext.TenantId;
        var now = Entity.UtcMicroseconds(clock.GetUtcNow());
        var expires = now.AddHours(options.Value.RetentionHours);
        var location = response.Location is { Length: > IdempotencyRecord.LocationMaxLength } text ? text[..IdempotencyRecord.LocationMaxLength] : response.Location;
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE idempotency_records
            SET state = {IdempotencyRecord.Completed}, response_status = {response.Status}, response_body = {response.Body},
                response_location = {location}, expires_at = {expires},
                version = version + 1, updated_at = {now}, updated_by = {callerId}
            WHERE tenant_id = {tenantId} AND caller_id = {callerId} AND key = {key} AND state = {IdempotencyRecord.InProgress}
            """,
            cancellationToken);
    }

    public async Task ReleaseAsync(string callerId, string key, CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId;
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM idempotency_records
            WHERE tenant_id = {tenantId} AND caller_id = {callerId} AND key = {key} AND state = {IdempotencyRecord.InProgress}
            """,
            cancellationToken);
    }
}
