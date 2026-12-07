using System.Globalization;

namespace Acme.Ticketing.Operations;

/// <summary>A refused command line or value: exit code 1.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>Words, then options: <c>--name value</c>, <c>--name=value</c> and the flags <c>--json</c>, <c>--yes</c>, <c>--all</c>.</summary>
public sealed class ParsedArgs
{
    private static readonly HashSet<string> Flags = ["json", "yes", "all", "help"];

    private readonly Dictionary<string, string?> _options = new(StringComparer.Ordinal);

    private ParsedArgs(List<string> words)
    {
        Words = words;
    }

    /// <summary>The command words and positional values in order, for example <c>events dead show 0197…</c>.</summary>
    public IReadOnlyList<string> Words { get; }

    public static ParsedArgs Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var words = new List<string>();
        var parsed = new ParsedArgs(words);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                words.Add(arg);
                continue;
            }

            var body = arg[2..];
            var equals = body.IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? body : body[..equals];
            if (name.Length == 0)
            {
                throw new UsageException($"Unknown option '{arg}'.");
            }

            if (Flags.Contains(name))
            {
                parsed._options[name] = equals < 0 ? "true" : body[(equals + 1)..];
                continue;
            }

            if (equals >= 0)
            {
                parsed._options[name] = body[(equals + 1)..];
            }
            else if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                parsed._options[name] = args[++i];
            }
            else
            {
                throw new UsageException($"Option --{name} needs a value.");
            }
        }

        return parsed;
    }

    public bool Flag(string name) => _options.TryGetValue(name, out var value) && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);

    public string? Option(string name) => _options.GetValueOrDefault(name);

    /// <summary>Refuses an option the command does not know, so a typo never runs a wider command than meant.</summary>
    public void Allow(params string[] names)
    {
        foreach (var option in _options.Keys.Where(k => !names.Contains(k, StringComparer.Ordinal) && k is not ("json" or "help")))
        {
            throw new UsageException($"Unknown option '--{option}' for this command.");
        }
    }

    public Guid? GuidOption(string name) =>
        Option(name) is { } text
            ? Guid.TryParse(text, out var id) ? id : throw new UsageException($"--{name} must be a GUID.")
            : null;

    public int? IntOption(string name, int min, int max)
    {
        if (Option(name) is not { } text)
        {
            return null;
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
        {
            throw new UsageException($"--{name} must be a whole number from {min} to {max}.");
        }

        return value;
    }
}
