using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Acme.Ticketing.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Application.Notifications;

/// <summary>
/// What a template may use. Only the fields a kind has are filled; <see cref="Tickets"/> carry codes, but the renderer lists a code
/// only in the attendee's confirmation (FR-1221).
/// </summary>
public sealed record TemplateModel(
    string OrganizerName,
    string? EventTitle,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    string? TimeZoneId,
    string? VenueName,
    string? OrderReference,
    IReadOnlyList<TicketLine>? Tickets,
    string? TicketTypeName,
    IReadOnlyList<string>? ChangedKinds);

/// <summary>A rendered message. <see cref="Subject"/> is set for email only, <see cref="Html"/> only when an HTML template exists.</summary>
public sealed record RenderedMessage(string? Subject, string Text, string? Html);

/// <summary>
/// Substitutes <c>{{name}}</c> placeholders from a fixed list (research R125). No logic, loops or includes: anything that is not
/// exactly <c>{{name}}</c> stays as written. Values are escaped for the target (HTML in the HTML part; control characters and line
/// breaks removed from subjects and SMS, SMS cut to <see cref="SmsMaxLength"/>). A template that names a placeholder it was given no
/// value for is replaced by the built-in default, so a bad file never breaks a send.
/// </summary>
public sealed partial class TemplateRenderer(TemplateCatalog catalog, ITimeZoneConverter zones, IOptions<NotificationOptions> options)
{
    public const int SmsMaxLength = 320;

    private const int SubjectMaxLength = 200;

    public RenderedMessage Render(string kind, string channel, Guid tenantId, string language, TemplateModel model)
    {
        if (channel == Domain.Notifications.ChannelRules.Email)
        {
            var subject = Fill(catalog, tenantId, language, $"{kind}.email.subject.txt", Values(kind, model, Target.Line));
            var text = Fill(catalog, tenantId, language, $"{kind}.email.txt", Values(kind, model, Target.Text));
            var html = FillOptional(catalog, tenantId, language, $"{kind}.email.html", Values(kind, model, Target.Html));
            return new RenderedMessage(Line(subject, SubjectMaxLength), text, html);
        }

        var body = Fill(catalog, tenantId, language, $"{kind}.{channel}.txt", Values(kind, model, Target.Line));
        return new RenderedMessage(null, channel == Domain.Notifications.ChannelRules.Sms ? Line(body, SmsMaxLength) : body, null);
    }

    private static string Fill(TemplateCatalog catalog, Guid tenantId, string language, string fileName, Dictionary<string, string> values)
    {
        var template = catalog.Find(tenantId, language, fileName);
        if (template is not null && TryReplace(template, values, out var rendered))
        {
            return rendered;
        }

        var fallback = TemplateCatalog.Default(fileName);
        if (fallback is null)
        {
            return string.Empty;
        }

        TryReplace(fallback, values, out var safe);
        return safe;
    }

    private static string? FillOptional(TemplateCatalog catalog, Guid tenantId, string language, string fileName, Dictionary<string, string> values)
    {
        var template = catalog.Find(tenantId, language, fileName);
        return template is not null && TryReplace(template, values, out var rendered) ? rendered : null;
    }

    private static bool TryReplace(string template, Dictionary<string, string> values, out string rendered)
    {
        var complete = true;
        rendered = PlaceholderPattern().Replace(
            template,
            match =>
            {
                if (values.TryGetValue(match.Groups[1].Value, out var value))
                {
                    return value;
                }

                complete = false;
                return string.Empty;
            });
        return complete;
    }

    private Dictionary<string, string> Values(string kind, TemplateModel model, Target target)
    {
        string Escape(string? value) => Encode(value ?? string.Empty, target);
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["organizerName"] = Escape(model.OrganizerName) };
        if (model.EventTitle is not null)
        {
            values["eventTitle"] = Escape(model.EventTitle);
        }

        if (model.StartsAt is { } starts)
        {
            values["eventStarts"] = Escape(FormatDate(starts, model.TimeZoneId));
        }

        if (model.EndsAt is { } ends)
        {
            values["eventEnds"] = Escape(FormatDate(ends, model.TimeZoneId));
        }

        if (model.EventTitle is not null)
        {
            values["venue"] = Escape(string.IsNullOrWhiteSpace(model.VenueName) ? "To be announced" : model.VenueName);
        }

        if (model.OrderReference is not null)
        {
            values["orderReference"] = Escape(model.OrderReference);
        }

        if (model.Tickets is { } tickets)
        {
            values["ticketCount"] = tickets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            values["tickets"] = TicketList(tickets, kind == NotificationKinds.OrderPaid, target);
        }

        if (model.TicketTypeName is not null)
        {
            values["ticketTypeName"] = Escape(model.TicketTypeName);
        }

        if (model.ChangedKinds is { } changes)
        {
            values["changes"] = Escape(string.Join(", ", changes));
        }

        return values;
    }

    private string TicketList(IReadOnlyList<TicketLine> tickets, bool includeCodes, Target target)
    {
        var max = options.Value.MaxTicketsListed;
        var lines = tickets
            .Take(max)
            .Select(t => Encode(includeCodes && !string.IsNullOrEmpty(t.Code) ? $"{t.TicketTypeName}: {t.Code}" : t.TicketTypeName, target))
            .ToList();
        if (tickets.Count > max)
        {
            lines.Add(Encode($"and {tickets.Count - max} more", target));
        }

        return target switch
        {
            Target.Html => string.Join("<br>\n", lines),
            Target.Line => string.Join(", ", lines),
            _ => string.Join('\n', lines),
        };
    }

    private string FormatDate(DateTimeOffset instant, string? timeZoneId)
    {
        var zone = string.IsNullOrWhiteSpace(timeZoneId) ? "UTC" : timeZoneId;
        return $"{zones.ToZone(instant, zone).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)} {zone}";
    }

    private static string Encode(string value, Target target) => target switch
    {
        Target.Html => WebUtility.HtmlEncode(value),
        Target.Line => Line(value, int.MaxValue),
        _ => StripControl(value, keepNewLines: true),
    };

    private static string Line(string value, int maxLength)
    {
        var clean = StripControl(value, keepNewLines: false).Trim();
        return clean.Length <= maxLength ? clean : clean[..maxLength];
    }

    private static string StripControl(string value, bool keepNewLines)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (!char.IsControl(c))
            {
                builder.Append(c);
            }
            else if (c == '\n' && keepNewLines)
            {
                builder.Append(c);
            }
            else if (c is '\n' or '\r' or '\t')
            {
                builder.Append(' ');
            }
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"\{\{([a-zA-Z][a-zA-Z0-9]*)\}\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex PlaceholderPattern();

    private enum Target
    {
        Text,
        Line,
        Html,
    }
}
