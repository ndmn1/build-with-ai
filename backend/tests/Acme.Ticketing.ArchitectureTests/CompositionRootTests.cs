using System.Text.RegularExpressions;

namespace Acme.Ticketing.ArchitectureTests;

/// <summary>
/// <c>Program.cs</c> is only the composition root: it calls each layer's <c>Add*</c>/<c>Use*</c> method and
/// nothing else (CB-03; FR-002).
/// </summary>
public sealed partial class CompositionRootTests
{
    private static readonly Regex[] AllowedStatements =
    [
        CreateBuilder(),
        AddLayerToServices(),
        AddLayerToBuilder(),
        BuildApp(),
        UseLayer(),
        RunApp(),
        PartialProgram(),
    ];

    [Fact]
    public void Program_contains_only_layer_registration_calls()
    {
        var statements = File.ReadAllLines(Path.Combine(RepositoryRoot(), "src", "Acme.Ticketing.Api", "Program.cs"))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal) && !line.StartsWith("using ", StringComparison.Ordinal))
            .ToList();

        statements.ShouldNotBeEmpty();
        var unexpected = statements.Where(s => !AllowedStatements.Any(r => r.IsMatch(s))).ToList();
        unexpected.ShouldBeEmpty("Program.cs may only call the layers' Add*/Use* methods, Build and Run.");

        statements.ShouldContain(s => s.Contains("AddApplication()", StringComparison.Ordinal));
        statements.ShouldContain(s => s.Contains("AddInfrastructure(builder.Configuration)", StringComparison.Ordinal));
        statements.ShouldContain(s => s.Contains("AddApi()", StringComparison.Ordinal));
        statements.ShouldContain(s => s.Contains("UseApi()", StringComparison.Ordinal));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Acme.Ticketing.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (Acme.Ticketing.slnx) not found.");
    }

    [GeneratedRegex(@"^var builder = WebApplication\.CreateBuilder\(args\);$")]
    private static partial Regex CreateBuilder();

    [GeneratedRegex(@"^builder\.Services\.Add(Application|Infrastructure)\((builder\.Configuration)?\);$")]
    private static partial Regex AddLayerToServices();

    [GeneratedRegex(@"^builder\.AddApi\(\);$")]
    private static partial Regex AddLayerToBuilder();

    [GeneratedRegex(@"^var app = builder\.Build\(\);$")]
    private static partial Regex BuildApp();

    [GeneratedRegex(@"^app\.UseApi\(\);$")]
    private static partial Regex UseLayer();

    [GeneratedRegex(@"^app\.Run\(\);$")]
    private static partial Regex RunApp();

    [GeneratedRegex(@"^public partial class Program;$")]
    private static partial Regex PartialProgram();
}
