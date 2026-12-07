using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// lookup → decode → load → single-flight → compare-and-store (research R100, R105). A cache that cannot be used, or an answer
/// that cannot be read, is a fallback to the loader and never an error. The loader's own exceptions (not found, validation,
/// conflict) pass through and store nothing. Exactly one of hit, miss or fallback is counted per read.
/// </summary>
public sealed class CachedReader(IReadCache cache, SingleFlight flights, CacheTelemetry telemetry, IOptions<CacheOptions> options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<T> ReadAsync<T>(CacheEntryKey key, Func<CancellationToken, Task<T>> load, CancellationToken cancellationToken)
        where T : class =>
        ReadAsync<T, T>(key, load, static answer => answer, static (stored, _) => Task.FromResult(stored), cancellationToken);

    /// <summary>
    /// The answer is stored as <typeparamref name="TStored"/> (<paramref name="toStored"/> of what the loader returned) and a hit
    /// is turned back into <typeparamref name="TResult"/> by <paramref name="fromStored"/>, which may add live data.
    /// </summary>
    public async Task<TResult> ReadAsync<TStored, TResult>(
        CacheEntryKey key,
        Func<CancellationToken, Task<TResult>> load,
        Func<TResult, TStored> toStored,
        Func<TStored, CancellationToken, Task<TResult>> fromStored,
        CancellationToken cancellationToken)
        where TStored : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(toStored);
        ArgumentNullException.ThrowIfNull(fromStored);

        var lookup = await cache.LookupAsync(key, cancellationToken);
        FallbackReason? fallback = lookup.Reason;
        if (lookup.Status == CacheLookupStatus.Hit)
        {
            if (TryDecode<TStored>(lookup.Payload, out var stored, out var failure))
            {
                telemetry.RecordHit(key.Kind);
                return await fromStored(stored, cancellationToken);
            }

            fallback = failure;
        }

        if (fallback is { } reason)
        {
            telemetry.RecordFallback(key.Kind, reason);
        }
        else
        {
            telemetry.RecordMiss(key.Kind);
        }

        var token = lookup.Token;
        return await flights.RunAsync(
            key.Key,
            token,
            async () =>
            {
                var answer = await load(cancellationToken);
                await cache.StoreAsync(key, token, Encode(toStored(answer)), options.Value.Ttl, cancellationToken);
                return answer;
            },
            cancellationToken);
    }

    private static string Encode<TStored>(TStored stored) =>
        $"{ShapeVersion.Of<TStored>()}|{JsonSerializer.Serialize(stored, Json)}";

    private static bool TryDecode<TStored>(string? payload, out TStored stored, out FallbackReason failure)
        where TStored : class
    {
        stored = null!;
        var separator = payload?.IndexOf('|') ?? -1;
        if (payload is null || separator <= 0)
        {
            failure = FallbackReason.Unreadable;
            return false;
        }

        if (!string.Equals(payload[..separator], ShapeVersion.Of<TStored>(), StringComparison.Ordinal))
        {
            failure = FallbackReason.ShapeMismatch;
            return false;
        }

        try
        {
            if (JsonSerializer.Deserialize<TStored>(payload.AsSpan(separator + 1), Json) is { } decoded)
            {
                stored = decoded;
                failure = default;
                return true;
            }
        }
        catch (JsonException)
        {
            // falls through: an undecodable value is replaced after the load
        }

        failure = FallbackReason.Unreadable;
        return false;
    }
}
