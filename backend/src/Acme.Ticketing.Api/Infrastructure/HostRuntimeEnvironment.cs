using Acme.Ticketing.Application.Abstractions;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>The host's answer to <see cref="IRuntimeEnvironment"/>: Development and the integration tests' Testing environment (see <see cref="Security.LocalCredentials"/>).</summary>
public sealed class HostRuntimeEnvironment(IHostEnvironment environment) : IRuntimeEnvironment
{
    public bool AllowsLocalCredentials => Security.LocalCredentials.AreAllowedIn(environment);
}
