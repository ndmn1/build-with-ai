using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.Application.Live;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Acme.Ticketing.UnitTests.Application.Live;

internal sealed class FakeLiveSender : ILiveSender
{
    private readonly object _lock = new();

    public List<LiveUpdate> Sent { get; } = [];

    public List<Guid> Resyncs { get; } = [];

    public LiveSendResult Result { get; set; } = LiveSendResult.Sent;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return Sent.Count;
            }
        }
    }

    public Task<LiveSendResult> SendAsync(LiveUpdate update, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (Result == LiveSendResult.Sent)
            {
                Sent.Add(update);
            }

            return Task.FromResult(Result);
        }
    }

    public Task<LiveSendResult> SendResyncAsync(Guid tenantId, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (Result == LiveSendResult.Sent)
            {
                Resyncs.Add(tenantId);
            }

            return Task.FromResult(Result);
        }
    }
}

internal sealed class FakeLiveFigures : ILiveFigures
{
    public List<TicketTypeFigure> Types { get; } = [];

    public int Admitted { get; set; }

    public Task<IReadOnlyList<TicketTypeFigure>> GetAvailabilityAsync(Guid eventId, IReadOnlyCollection<Guid>? ticketTypeIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TicketTypeFigure>>([.. Types.Where(t => ticketTypeIds is null || ticketTypeIds.Contains(t.TicketTypeId))]);

    public Task<int> GetAdmittedAsync(Guid eventId, CancellationToken cancellationToken) => Task.FromResult(Admitted);
}

internal sealed class FakeLiveOrganizers : IOrganizerDirectory
{
    public bool Active { get; set; } = true;

    public Task<bool> IsActiveAsync(Guid organizerId, CancellationToken cancellationToken) => Task.FromResult(Active);
}

internal static class LiveFixtures
{
    public static readonly Guid Tenant = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");

    public static readonly Guid EventId = Guid.Parse("0193f1d2-0000-7000-8000-0000000000e1");

    public static IOptions<LiveOptions> Options(Action<LiveOptions>? change = null)
    {
        var options = new LiveOptions { Enabled = true };
        change?.Invoke(options);
        return Microsoft.Extensions.Options.Options.Create(options);
    }

    public static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
}
