using System.Text.Json;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>Turns property paths into the camelCase field names used in <c>errors</c> keys.</summary>
public static class FieldNames
{
    /// <summary><c>StartsAt</c> → <c>startsAt</c>; <c>$.startsAt</c> → <c>startsAt</c>; <c>Items[0].Name</c> → <c>items[0].name</c>.</summary>
    public static string ToCamelCase(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var trimmed = path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path;
        var segments = trimmed.Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            segments[i] = JsonNamingPolicy.CamelCase.ConvertName(segments[i]);
        }

        return string.Join('.', segments);
    }
}
