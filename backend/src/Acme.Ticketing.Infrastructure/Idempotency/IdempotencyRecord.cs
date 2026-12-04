using Acme.Ticketing.Domain.Common;

namespace Acme.Ticketing.Infrastructure.Idempotency;

/// <summary>
/// One claimed <c>Idempotency-Key</c> of one caller in one organizer (data-model.md "IdempotencyRecord", API-10, research
/// R57). Infrastructure only: not a domain concept and never exposed by the API. Claims, takeovers and completions are raw
/// SQL in <see cref="EfIdempotencyStore"/>, which writes the id, version and stamps itself; EF Core only reads it.
/// </summary>
public sealed class IdempotencyRecord : Entity, ITenantOwned
{
    public const int CallerIdMaxLength = 100;

    public const int KeyMaxLength = 100;

    public const int LocationMaxLength = 500;

    public const string InProgress = "in_progress";

    public const string Completed = "completed";

    private IdempotencyRecord()
    {
    }

    public Guid TenantId { get; private set; }

    public string CallerId { get; private set; } = string.Empty;

    public string Key { get; private set; } = string.Empty;

    /// <summary>SHA-256 of method, path and the canonical body without <c>paymentToken</c>.</summary>
    public byte[] Fingerprint { get; private set; } = [];

    /// <summary><see cref="InProgress"/> or <see cref="Completed"/>.</summary>
    public string State { get; private set; } = InProgress;

    public DateTimeOffset LeaseExpiresAt { get; private set; }

    public int? ResponseStatus { get; private set; }

    public string? ResponseBody { get; private set; }

    public string? ResponseLocation { get; private set; }

    /// <summary>After this the key counts as new: completion + retention, or the lease end while in progress.</summary>
    public DateTimeOffset ExpiresAt { get; private set; }
}
