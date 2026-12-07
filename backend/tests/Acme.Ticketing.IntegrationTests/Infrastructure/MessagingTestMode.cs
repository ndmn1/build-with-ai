namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// The messaging mode of the whole integration run, from <c>ACME_TEST_MESSAGING</c> (feature 012 T024, FR-1237): <c>off</c> (default),
/// <c>memory</c> (events, notifications and live updates on, Memory transport, recording SMS, Mailpit email, no backplane), <c>rabbit</c>
/// (as <c>memory</c> with RabbitMQ and the Redis backplane) or <c>unreachable</c> (each provider points at a cut <see cref="TcpFaultProxy"/>:
/// the service must start and every request must behave as with the switches off). The same suites must give the same results in all four.
/// </summary>
public static class MessagingTestMode
{
    public const string Off = "off";

    public const string Memory = "memory";

    public const string Rabbit = "rabbit";

    public const string Unreachable = "unreachable";

    /// <summary>
    /// The overall readiness status the suite expects while nothing else is wrong: with every provider unreachable the service is up but
    /// the provider checks report Degraded, so readiness is Degraded (still 200); in every other mode it is Healthy.
    /// </summary>
    public static string ExpectedReadiness => Value == Unreachable ? "Degraded" : "Healthy";

    public static string Value => Parse(Environment.GetEnvironmentVariable("ACME_TEST_MESSAGING"));

    public static string Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        Memory => Memory,
        Rabbit => Rabbit,
        Unreachable => Unreachable,
        _ => Off,
    };

    /// <summary>True when the mode reads mail from Mailpit.</summary>
    public static bool NeedsMailpit(string mode) => mode is Memory or Rabbit;

    public static bool NeedsRabbitMq(string mode) => mode is Rabbit;

    /// <summary>
    /// The settings of <paramref name="mode"/> (every key of contracts/settings.md the mode sets), with short retry and poll times so
    /// tests do not wait. An explicit setting of a test wins over these. Unknown keys are harmless while a capability is not built.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> Settings(string mode, PostgresFixture fixture)
    {
        if (mode == Off)
        {
            return new Dictionary<string, string?>();
        }

        var settings = new Dictionary<string, string?>
        {
            ["Messaging:Enabled"] = "true",
            ["Messaging:Outbox:PollIntervalMilliseconds"] = "100",
            ["Messaging:Consumers:RetryBaseSeconds"] = "1",
            ["Messaging:Consumers:RetryMaxSeconds"] = "8",
            ["Notifications:Enabled"] = "true",
            ["Notifications:PollIntervalMilliseconds"] = "100",
            ["Notifications:RetryBaseSeconds"] = "1",
            ["Notifications:RetryMaxSeconds"] = "8",
            ["Notifications:Email:Provider"] = "Smtp",
            ["Notifications:Email:FromAddress"] = "tickets@acme.test",
            ["Notifications:Email:Smtp:Security"] = "None",
            ["Notifications:Sms:Provider"] = "Recording",
            ["Live:Enabled"] = "true",
            ["Live:Backplane:Provider"] = "None",
        };

        switch (mode)
        {
            case Memory:
                settings["Messaging:Provider"] = "Memory";
                SetSmtp(settings, "127.0.0.1", fixture.MailpitSmtpPort);
                break;
            case Rabbit:
                settings["Messaging:Provider"] = "RabbitMq";
                settings["Messaging:RabbitMq:ConnectionString"] = fixture.RabbitMqConnectionString;
                SetSmtp(settings, "127.0.0.1", fixture.MailpitSmtpPort);
                settings["Live:Backplane:Provider"] = "Redis";
                settings["Live:Backplane:ConnectionString"] = fixture.RedisConnectionString;
                break;
            case Unreachable:
                settings["Messaging:Provider"] = "RabbitMq";
                settings["Messaging:RabbitMq:ConnectionString"] = $"amqp://acme:acme@127.0.0.1:{fixture.UnreachableBrokerProxy.Port}/";
                SetSmtp(settings, "127.0.0.1", fixture.UnreachableSmtpProxy.Port);
                settings["Live:Backplane:Provider"] = "Redis";
                settings["Live:Backplane:ConnectionString"] = fixture.UnreachableBackplaneProxy.Endpoint;
                break;
        }

        return settings;
    }

    private static void SetSmtp(Dictionary<string, string?> settings, string host, int port)
    {
        settings["Notifications:Email:Smtp:Host"] = host;
        settings["Notifications:Email:Smtp:Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
