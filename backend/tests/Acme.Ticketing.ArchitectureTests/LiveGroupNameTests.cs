using System.Reflection;
using System.Text.RegularExpressions;
using Acme.Ticketing.Api.Live;

namespace Acme.Ticketing.ArchitectureTests;

/// <summary>
/// Live update group names are built on the server, from the validated tenant, by <c>LiveKinds.Group</c> and <c>LiveKinds.AllGroup</c> only
/// (feature 012 FR-1224, SC-1207). No code builds a group name from client input: the hub has no client-callable method, every call that
/// names a group takes its argument from those two functions, and no other source file writes the <c>t:&lt;tenant&gt;:</c> pattern.
/// </summary>
public sealed partial class LiveGroupNameTests
{
    private static readonly string[] SourceProjects = ["Domain", "Application", "Infrastructure", "Api", "Operations"];

    [Fact]
    public void The_hub_has_no_method_a_client_can_call()
    {
        var methods = typeof(LiveHub).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        methods.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal)
            .ShouldBe(["OnConnectedAsync", "OnDisconnectedAsync"]);
        methods.ShouldAllBe(m => m.GetBaseDefinition().DeclaringType != typeof(LiveHub), "Only the two overrides of Hub may be public.");
    }

    [Fact]
    public void Every_call_that_names_a_group_takes_the_name_from_LiveKinds()
    {
        var calls = new List<string>();
        foreach (var file in SourceFiles())
        {
            var text = File.ReadAllText(file);
            foreach (Match m in GroupCall().Matches(text))
            {
                calls.Add($"{Path.GetFileName(file)}: {m.Value}");
            }
        }

        calls.ShouldNotBeEmpty("The hub and the sender must name groups somewhere; if this list is empty the scan is broken.");
        calls.ShouldAllBe(c => c.Contains("LiveKinds.Group(", StringComparison.Ordinal) || c.Contains("LiveKinds.AllGroup(", StringComparison.Ordinal)
                || c.Contains("(group,", StringComparison.Ordinal) || c.Contains("(group)", StringComparison.Ordinal),
            "A group is named only through LiveKinds.Group or LiveKinds.AllGroup (or a variable they produced).");
    }

    [Fact]
    public void Group_name_variables_are_assigned_only_from_LiveKinds()
    {
        // LiveSender.DeliverAsync receives the group as a parameter: its two callers pass LiveKinds.Group / LiveKinds.AllGroup.
        var sender = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Acme.Ticketing.Api", "Live", "LiveSender.cs"));
        DeliverCall().Matches(sender).Select(m => m.Groups["group"].Value)
            .ShouldAllBe(g => g.StartsWith("LiveKinds.Group(", StringComparison.Ordinal) || g.StartsWith("LiveKinds.AllGroup(", StringComparison.Ordinal));
        DeliverCall().Count(sender).ShouldBe(2);
    }

    [Fact]
    public void No_source_file_but_LiveKinds_writes_the_group_name_pattern()
    {
        var offenders = SourceFiles()
            .Where(f => !Path.GetFileName(f).Equals("LiveKinds.cs", StringComparison.Ordinal))
            .Where(f => GroupPattern().IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .ToList();
        offenders.ShouldBeEmpty("Only LiveKinds.cs may write a group name such as $\"t:{tenant}:{kind}\".");
    }

    private static IEnumerable<string> SourceFiles() =>
        SourceProjects.SelectMany(p => Directory.GetFiles(Path.Combine(RepositoryRoot(), "src", $"Acme.Ticketing.{p}"), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string RepositoryRoot() => LayerDependencyTests.RepositoryRoot();

    [GeneratedRegex(@"(AddToGroupAsync|RemoveFromGroupAsync|(?<!LiveKinds)\.Group)\([^;\n]*")]
    private static partial Regex GroupCall();

    [GeneratedRegex(@"(?<!>\s)DeliverAsync\([^,]+,\s*[^,]+,\s*(?<group>[^,]+(?:\([^)]*\))?),")]
    private static partial Regex DeliverCall();

    [GeneratedRegex(@"""t:")]
    private static partial Regex GroupPattern();
}
