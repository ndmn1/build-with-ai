using Acme.Ticketing.Application.Caching;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Caching;

/// <summary>Reads and raises the one-row <c>cache_epoch</c> table.</summary>
public interface ICacheEpochStore
{
    Task<long> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Raises the epoch by one and returns the value read back.</summary>
    Task<long> RaiseAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The epoch that is part of every scope key (research R101): raising it makes every kept answer unusable at once. It lives in the
/// database because only the database is a second shared place that survives a cache outage and a restart.
/// </summary>
public interface ICacheEpoch
{
    /// <summary>True while a raise that failed is waiting for a retry: lookups and stores report epoch-pending.</summary>
    bool BumpPending { get; }

    /// <summary>The epoch, or <see langword="null"/> when it cannot be known now (a raise is pending, or the database could not be read).</summary>
    ValueTask<long?> CurrentAsync(CancellationToken cancellationToken);

    /// <summary>Marks the cached value as not to be trusted: it is read again before the next use.</summary>
    void Distrust();

    /// <summary>Raises the epoch and adopts it. Returns false (and sets <see cref="BumpPending"/>) when the database could not be reached. Never throws.</summary>
    ValueTask<bool> RaiseAsync(CancellationToken cancellationToken);
}

public sealed class CacheEpoch(ICacheEpochStore store, IOptions<CacheOptions> options, TimeProvider clock) : ICacheEpoch, IDisposable
{
    private static readonly TimeSpan PendingRetry = TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim _refresh = new(1, 1);
    private long? _value;
    private DateTimeOffset _lastRead;
    private DateTimeOffset _lastRaiseAttempt;
    private volatile bool _distrust = true;
    private volatile bool _pending;

    public bool BumpPending => _pending;

    public void Dispose() => _refresh.Dispose();

    public void Distrust() => _distrust = true;

    public async ValueTask<long?> CurrentAsync(CancellationToken cancellationToken)
    {
        if (_pending)
        {
            if (clock.GetUtcNow() - _lastRaiseAttempt < PendingRetry || !await RaiseAsync(cancellationToken))
            {
                return null;
            }
        }

        if (IsFresh())
        {
            return _value;
        }

        await _refresh.WaitAsync(cancellationToken);
        try
        {
            if (IsFresh())
            {
                return _value;
            }

            _value = await store.ReadAsync(cancellationToken);
            _lastRead = clock.GetUtcNow();
            _distrust = false;
            return _value;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            _refresh.Release();
        }
    }

    public async ValueTask<bool> RaiseAsync(CancellationToken cancellationToken)
    {
        try
        {
            var raised = await store.RaiseAsync(cancellationToken);
            _value = raised;
            _lastRead = clock.GetUtcNow();
            _distrust = false;
            _pending = false;
            return true;
        }
        catch (Exception)
        {
            _lastRaiseAttempt = clock.GetUtcNow();
            _pending = true;
            return false;
        }
    }

    private bool IsFresh() =>
        !_distrust && _value is not null && clock.GetUtcNow() - _lastRead < TimeSpan.FromSeconds(options.Value.EpochCheckSeconds);
}
