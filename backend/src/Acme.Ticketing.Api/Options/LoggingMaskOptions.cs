using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Api.Options;

/// <summary>
/// Settings section <c>Logging:Masking</c> (SEC-05). Log properties whose name contains any of these
/// values (case-insensitive) are written as <c>***</c>, including inside destructured objects.
/// </summary>
public sealed class LoggingMaskOptions
{
    public const string SectionName = "Logging:Masking";

    public const string Mask = "***";

    public static readonly IReadOnlyList<string> DefaultPropertyNames =
        ["Password", "Secret", "Token", "Authorization", "Cookie", "Email", "Phone", "CardNumber", "BuyerName", "BuyerEmail", "PaymentToken", "TicketCode", "Recipient", "ToAddress", "ReplyTo"];

    public IList<string> PropertyNames { get; } = [];

    public bool IsSensitive(string propertyName) =>
        PropertyNames.Any(n => propertyName.Contains(n, StringComparison.OrdinalIgnoreCase));
}

public sealed class LoggingMaskOptionsSetup : IPostConfigureOptions<LoggingMaskOptions>
{
    public void PostConfigure(string? name, LoggingMaskOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.PropertyNames.Count == 0)
        {
            foreach (var property in LoggingMaskOptions.DefaultPropertyNames)
            {
                options.PropertyNames.Add(property);
            }
        }
    }
}
