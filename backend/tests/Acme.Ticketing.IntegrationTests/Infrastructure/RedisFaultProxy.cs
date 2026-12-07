namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// A <see cref="TcpFaultProxy"/> in front of the Redis container (feature 011 research R110). Takes the address as the container
/// reports it (<c>host:port</c>).
/// </summary>
public sealed class RedisFaultProxy(string target) : TcpFaultProxy(HostOf(target), PortOf(target))
{
    private static string HostOf(string target) => target.Split(',')[0].Split(':')[0];

    private static int PortOf(string target) => int.Parse(target.Split(',')[0].Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
}
