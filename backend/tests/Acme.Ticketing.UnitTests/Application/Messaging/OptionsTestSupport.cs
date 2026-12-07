using Microsoft.Extensions.Configuration;

namespace Acme.Ticketing.UnitTests.Application.Messaging;

/// <summary>Builds configuration from flat key/value pairs, the way environment variables and appsettings reach the binder.</summary>
internal static class OptionsTestSupport
{
    /// <summary>Later pairs replace earlier ones with the same key, so a test can override a default of its helper.</summary>
    public static IConfiguration Configuration(params (string Key, string? Value)[] values)
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            map[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(map).Build();
    }

    public static T Bind<T>(IConfiguration configuration, string section)
        where T : class, new() => configuration.GetSection(section).Get<T>() ?? new T();
}
