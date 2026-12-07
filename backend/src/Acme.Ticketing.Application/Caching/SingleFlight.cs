using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Acme.Ticketing.Application.Caching;

/// <summary>
/// Per-process single-flight keyed by (entry key, scope token) (research R100). The first caller for a key and token runs the
/// load; callers that arrive while it runs wait for its result. Keying by token means a caller that arrives after a write has a
/// new token and starts its own load. If the leader fails or is cancelled, the waiters elect a new leader among themselves, a
/// few times at most, and then load on their own, so a leader's cancellation never fails other requests.
/// </summary>
public sealed class SingleFlight
{
    private const int Elections = 3;

    private readonly ConcurrentDictionary<(string Key, string Token), TaskCompletionSource<object?>> _flights = new();

    public async Task<T> RunAsync<T>(string key, string token, Func<Task<T>> load, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(load);
        var flight = (key, token);
        for (var election = 0; election < Elections; election++)
        {
            var mine = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_flights.TryAdd(flight, mine))
            {
                // The flight is removed before it is completed, so a waiter that wakes up and elects again never finds the old one.
                try
                {
                    var result = await load();
                    Remove(flight, mine);
                    mine.SetResult(result);
                    return result;
                }
                catch (Exception exception)
                {
                    Remove(flight, mine);
                    mine.TrySetException(exception);
                    _ = mine.Task.Exception; // observed here: the waiters only retry
                    ExceptionDispatchInfo.Capture(exception).Throw();
                    throw;
                }
            }

            if (!_flights.TryGetValue(flight, out var leader))
            {
                continue;
            }

            try
            {
                return (T)(await leader.Task.WaitAsync(cancellationToken))!;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // the leader failed or was cancelled: elect again
            }
        }

        return await load();
    }

    private void Remove((string Key, string Token) flight, TaskCompletionSource<object?> mine) =>
        _flights.TryRemove(new KeyValuePair<(string Key, string Token), TaskCompletionSource<object?>>(flight, mine));
}
