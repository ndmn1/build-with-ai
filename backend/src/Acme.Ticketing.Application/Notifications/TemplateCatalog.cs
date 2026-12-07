using System.Text.RegularExpressions;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// Finds the template text for one file name (research R125): <c>organizers/&lt;tenantId&gt;/&lt;language&gt;/…</c>, then
/// <c>&lt;language&gt;/…</c>, then <c>en/…</c>, then the built-in default, so a missing file never fails a send. A language that is
/// not a plain code (letters and dashes) is never used to build a path.
/// </summary>
public sealed partial class TemplateCatalog(ITemplateSource source)
{
    public const string FallbackLanguage = "en";

    /// <summary>The template text, or <see langword="null"/> when no file and no built-in default exists (an optional HTML part).</summary>
    public string? Find(Guid tenantId, string language, string fileName)
    {
        var safe = LanguagePattern().IsMatch(language) ? language : FallbackLanguage;
        foreach (var path in Candidates(tenantId, safe, fileName))
        {
            var text = source.Read(path);
            if (!string.IsNullOrEmpty(text))
            {
                return text;
            }
        }

        return TemplateDefaults.Find(fileName);
    }

    /// <summary>The built-in default for a file name, used when a template cannot be rendered.</summary>
    public static string? Default(string fileName) => TemplateDefaults.Find(fileName);

    private static IEnumerable<string> Candidates(Guid tenantId, string language, string fileName)
    {
        yield return $"organizers/{tenantId}/{language}/{fileName}";
        yield return $"{language}/{fileName}";
        if (language != FallbackLanguage)
        {
            yield return $"{FallbackLanguage}/{fileName}";
        }
    }

    [GeneratedRegex("^[a-zA-Z]{2,3}(-[a-zA-Z0-9]{2,8})*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex LanguagePattern();
}

/// <summary>The built-in default text of every template: the last step of the lookup, always renderable from the placeholders given.</summary>
internal static class TemplateDefaults
{
    private static readonly Dictionary<string, string> Files = Build();

    public static string? Find(string fileName) => Files.GetValueOrDefault(fileName);

    private static Dictionary<string, string> Build()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        Add(
            files, "order-paid",
            "Your tickets for {{eventTitle}}",
            "Thank you for your order {{orderReference}} for {{eventTitle}}.\nWhen: {{eventStarts}}\nWhere: {{venue}}\n\nTickets ({{ticketCount}}):\n{{tickets}}\n\nShow your ticket code at the door.\n\n{{organizerName}}",
            "{{organizerName}}: order {{orderReference}} confirmed for {{eventTitle}} on {{eventStarts}}, {{ticketCount}} ticket(s).");
        Add(
            files, "alert-order-paid",
            "Order paid for {{eventTitle}}",
            "Order {{orderReference}} was paid for {{eventTitle}} ({{ticketCount}} ticket(s)).\n\n{{organizerName}}",
            "{{organizerName}}: order {{orderReference}} paid for {{eventTitle}}.");
        Add(
            files, "alert-order-cancelled",
            "Order cancelled for {{eventTitle}}",
            "Order {{orderReference}} was cancelled for {{eventTitle}}.\n\n{{organizerName}}",
            "{{organizerName}}: order {{orderReference}} cancelled for {{eventTitle}}.");
        Add(
            files, "alert-order-refunded",
            "Order refunded for {{eventTitle}}",
            "Order {{orderReference}} was refunded for {{eventTitle}}.\n\n{{organizerName}}",
            "{{organizerName}}: order {{orderReference}} refunded for {{eventTitle}}.");
        Add(
            files, "alert-order-expired",
            "Order expired for {{eventTitle}}",
            "Order {{orderReference}} expired for {{eventTitle}} and its tickets were released.\n\n{{organizerName}}",
            "{{organizerName}}: order {{orderReference}} expired for {{eventTitle}}.");
        Add(
            files, "alert-event-changed",
            "{{eventTitle}} was changed",
            "{{eventTitle}} was changed ({{changes}}).\nWhen: {{eventStarts}}\nWhere: {{venue}}\n\n{{organizerName}}",
            "{{organizerName}}: {{eventTitle}} changed ({{changes}}).");
        Add(
            files, "alert-sold-out",
            "{{ticketTypeName}} is sold out for {{eventTitle}}",
            "The ticket type {{ticketTypeName}} is sold out for {{eventTitle}}.\n\n{{organizerName}}",
            "{{organizerName}}: {{ticketTypeName}} is sold out for {{eventTitle}}.");
        Add(
            files, "test",
            "Test message from {{organizerName}}",
            "This is a test notification sent by {{organizerName}}.",
            "{{organizerName}}: test notification.");
        return files;
    }

    private static void Add(Dictionary<string, string> files, string kind, string subject, string email, string sms)
    {
        files[$"{kind}.email.subject.txt"] = subject;
        files[$"{kind}.email.txt"] = email;
        files[$"{kind}.sms.txt"] = sms;
    }
}
