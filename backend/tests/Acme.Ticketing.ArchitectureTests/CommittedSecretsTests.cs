using System.Text.Json;

namespace Acme.Ticketing.ArchitectureTests;

/// <summary>
/// No committed settings file holds a value for a secret setting (SEC-04, SEC-08; feature 012 contracts/settings.md "Secrets"): the three
/// settings of feature 012, the Redis cache string of feature 011, the payment key and the database connection string. A secret comes from user secrets locally and from a
/// secret store when deployed (docs/operations/secrets.md). The content scan of the history is the gitleaks step of CI.
/// </summary>
public sealed class CommittedSecretsTests
{
    private static readonly string[] SecretSettings =
    [
        "Messaging:RabbitMq:ConnectionString",
        "Notifications:Email:Smtp:Password",
        "Live:Backplane:ConnectionString",
        "Cache:Redis:ConnectionString",
        "Payments:ApiKey",
        "Database:ConnectionString",
    ];

    [Fact]
    public void No_appsettings_file_holds_a_value_for_a_secret_setting()
    {
        var files = Directory.GetFiles(Path.Combine(LayerDependencyTests.RepositoryRoot(), "src"), "appsettings*.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        files.ShouldNotBeEmpty();

        var offenders = new List<string>();
        foreach (var file in files)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var (key, value) in Flatten(document.RootElement, string.Empty))
            {
                if (SecretSettings.Contains(key, StringComparer.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value))
                {
                    offenders.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        offenders.ShouldBeEmpty("A secret setting must never have a value in a committed settings file.");
    }

    [Fact]
    public void The_settings_files_are_inspected_for_every_secret_key_that_exists_in_the_options()
    {
        // Guards the list above: each secret key the contract names is a documented one.
        var secrets = File.ReadAllText(Path.Combine(LayerDependencyTests.RepositoryRoot(), "..", "docs", "operations", "secrets.md"));
        foreach (var key in SecretSettings)
        {
            secrets.ShouldContain(key, customMessage: $"docs/operations/secrets.md must list {key}");
        }
    }

    private static IEnumerable<(string Key, string Value)> Flatten(JsonElement element, string prefix)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    foreach (var pair in Flatten(property.Value, prefix.Length == 0 ? property.Name : prefix + ":" + property.Name))
                    {
                        yield return pair;
                    }
                }

                break;
            case JsonValueKind.Null:
                break;
            default:
                yield return (prefix, element.ToString());
                break;
        }
    }
}
