using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.Application.Messaging;

namespace Acme.Ticketing.Operations;

/// <summary>Plain text, one row per line with tab separators, or the same rows as one JSON array (<c>--json</c>).</summary>
internal static class Output
{
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    public static string State(DeadEvent row) =>
        row.ReplayedAt is not null ? "replayed" : row.ReplayRequestedAt is not null ? "pending" : "none";

    public static JsonObject ToJson(DeadEvent row) => new()
    {
        ["id"] = row.Id,
        ["tenantId"] = row.TenantId,
        ["consumer"] = row.Consumer,
        ["type"] = row.Type,
        ["messageId"] = row.MessageId,
        ["attempts"] = row.Attempts,
        ["deadAt"] = row.DeadAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        ["reason"] = row.Reason,
        ["replayState"] = State(row),
    };

    public static string ToLine(DeadEvent row) => string.Join(
        '\t',
        row.Id,
        row.TenantId,
        row.Consumer,
        row.Type,
        row.MessageId,
        row.Attempts.ToString(CultureInfo.InvariantCulture),
        row.DeadAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        Single(row.Reason),
        State(row));

    public static async Task WriteRowsAsync(CommandContext context, IReadOnlyList<DeadEvent> rows)
    {
        if (context.Json)
        {
            await context.Output.WriteLineAsync(new JsonArray([.. rows.Select(r => (JsonNode?)ToJson(r))]).ToJsonString(Compact));
            return;
        }

        foreach (var row in rows)
        {
            await context.Output.WriteLineAsync(ToLine(row));
        }
    }

    private static string Single(string text) => text.ReplaceLineEndings(" ").Replace('\t', ' ');
}
