using Acme.Ticketing.Application.Notifications;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Notifications;

/// <summary>
/// Reads template files under <c>Notifications:TemplatesPath</c> (research R125); a relative root is resolved against the
/// application's folder. A missing file is <see langword="null"/>, never an error, so a send always has a fallback. A path that
/// is rooted, contains <c>..</c> or backslashes, or leaves the root is refused (read as missing).
/// </summary>
internal sealed class FileTemplateSource(IOptions<NotificationOptions> options) : ITemplateSource
{
    private const int MaxTemplateBytes = 64 * 1024;

    public string? Read(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains("..", StringComparison.Ordinal) || relativePath.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        var root = Path.GetFullPath(options.Value.TemplatesPath, AppContext.BaseDirectory);
        var file = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length <= MaxTemplateBytes ? File.ReadAllText(file) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
