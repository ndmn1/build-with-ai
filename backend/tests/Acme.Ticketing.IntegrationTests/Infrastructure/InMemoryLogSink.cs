using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>Captures Serilog events written by the app under test.</summary>
public sealed class InMemoryLogSink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public IReadOnlyList<LogEvent> Events => [.. _events];

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);

    public void Clear() => _events.Clear();

    public IReadOnlyList<LogEvent> ForCorrelationId(string correlationId) =>
        [.. Events.Where(e => e.Properties.TryGetValue("CorrelationId", out var value)
            && value is ScalarValue { Value: string id }
            && id == correlationId)];

    /// <summary>Warning-or-above events for one request: the "logged exactly once" check (API-07).</summary>
    public IReadOnlyList<LogEvent> ErrorsFor(string correlationId) =>
        [.. ForCorrelationId(correlationId).Where(e => e.Level >= LogEventLevel.Warning && !IsCacheLine(e))];

    /// <summary>The read cache's own warnings (it logs while a request runs and the cache is unreachable) are not the request's error (feature 011).</summary>
    private static bool IsCacheLine(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue("SourceContext", out var source) && source.ToString().Contains(".Caching.", StringComparison.Ordinal);

    /// <summary>Waits briefly for events written after the response was sent (request logging runs last).</summary>
    public async Task<IReadOnlyList<LogEvent>> WaitForAsync(Func<IReadOnlyList<LogEvent>, bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(2));
        while (true)
        {
            var events = Events;
            if (condition(events) || DateTime.UtcNow > deadline)
            {
                return events;
            }

            await Task.Delay(25);
        }
    }
}
