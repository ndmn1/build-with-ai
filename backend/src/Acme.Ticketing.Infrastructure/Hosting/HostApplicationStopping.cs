using Acme.Ticketing.Application.Abstractions;
using Microsoft.Extensions.Hosting;

namespace Acme.Ticketing.Infrastructure.Hosting;

/// <summary>The host's stopping token, for work that must not stop when the client disconnects (OBS-06).</summary>
public sealed class HostApplicationStopping(IHostApplicationLifetime lifetime) : IApplicationStopping
{
    public CancellationToken Token => lifetime.ApplicationStopping;
}
