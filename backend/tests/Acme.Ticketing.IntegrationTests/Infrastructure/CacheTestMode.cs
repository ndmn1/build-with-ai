using System.Net;
using System.Net.Sockets;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// The cache mode of the whole integration run, from <c>ACME_TEST_CACHE</c> (feature 011 research R110, FR-1120): <c>off</c> (default),
/// <c>redis</c> (the shared Redis container) or <c>unreachable</c> (a closed port). The same suites must give the same results in all three.
/// </summary>
public static class CacheTestMode
{
    public const string Off = "off";

    public const string Redis = "redis";

    public const string Unreachable = "unreachable";

    public static string Value => Environment.GetEnvironmentVariable("ACME_TEST_CACHE")?.Trim().ToLowerInvariant() switch
    {
        Redis => Redis,
        Unreachable => Unreachable,
        _ => Off,
    };

    /// <summary>The cache settings the mode adds to every factory; an explicit setting of a test wins.</summary>
    public static IReadOnlyDictionary<string, string?> Settings(string redisConnectionString) => Value switch
    {
        Redis => new Dictionary<string, string?>
        {
            ["Cache:Enabled"] = "true",
            ["Cache:Provider"] = "Redis",
            ["Cache:Redis:ConnectionString"] = redisConnectionString,
        },
        Unreachable => new Dictionary<string, string?>
        {
            ["Cache:Enabled"] = "true",
            ["Cache:Provider"] = "Redis",
            ["Cache:Redis:ConnectionString"] = $"127.0.0.1:{ClosedPort}",
        },
        _ => new Dictionary<string, string?>(),
    };

    /// <summary>A port nobody listens on, chosen once per run.</summary>
    public static int ClosedPort { get; } = FreeTcpPort();

    public static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
