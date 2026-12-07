using System.Xml.Linq;
using Acme.Ticketing.Api;
using ArchUnitNET.Domain;
using ArchUnitNET.Fluent;
using ArchUnitNET.Fluent.Syntax.Elements.Types;
using ArchUnitNET.Loader;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using ApplicationLayer = Acme.Ticketing.Application.DependencyInjection;
using Assembly = System.Reflection.Assembly;
using DomainEntity = Acme.Ticketing.Domain.Common.Entity;
using InfrastructureLayer = Acme.Ticketing.Infrastructure.DependencyInjection;

namespace Acme.Ticketing.ArchitectureTests;

/// <summary>
/// Clean Architecture dependency rules (A01, TST-05; FR-001, SC-008): dependencies point inward and
/// provider-specific code stays in Infrastructure.
/// </summary>
public sealed class LayerDependencyTests
{
    private static readonly Assembly DomainAssembly = typeof(DomainEntity).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(ApplicationLayer).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(InfrastructureLayer).Assembly;
    private static readonly Assembly ApiAssembly = typeof(DependencyInjection).Assembly;

    private static readonly Architecture Architecture = new ArchLoader()
        .LoadAssemblies(DomainAssembly, ApplicationAssembly, InfrastructureAssembly, ApiAssembly)
        .Build();

    private const string EntityFrameworkCore = @"^Microsoft\.EntityFrameworkCore(\..*)?$";
    private const string AspNetCore = @"^Microsoft\.AspNetCore(\..*)?$";
    private const string Npgsql = @"^Npgsql(\..*)?$";
    private const string NodaTime = @"^NodaTime(\..*)?$";
    private const string StackExchangeRedis = @"^StackExchange\.Redis(\..*)?$";
    private const string Polly = @"^Polly(\..*)?$";
    private const string RabbitMq = @"^RabbitMQ\.Client(\..*)?$";
    private const string MailKit = @"^(MailKit|MimeKit)(\..*)?$";
    private const string AwsSdk = @"^(Amazon|AWSSDK)(\..*)?$";
    private const string SignalR = @"^Microsoft\.AspNetCore\.SignalR(\..*)?$";
    private const string HttpResilience = @"^Microsoft\.Extensions\.Http\.Resilience(\..*)?$";

    [Fact]
    public void Domain_does_not_depend_on_frameworks_databases_or_other_layers()
    {
        AssertNoViolations(TypesIn(DomainAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(EntityFrameworkCore));
        AssertNoViolations(TypesIn(DomainAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(AspNetCore));
        AssertNoViolations(TypesIn(DomainAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(Npgsql));
        AssertNoViolations(TypesIn(DomainAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(@"^Acme\.Ticketing\.(Application|Infrastructure|Api)(\..*)?$"));
    }

    [Fact]
    public void Domain_assembly_references_no_package_or_other_layer()
    {
        var references = DomainAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        references.ShouldNotContain(n => n.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        references.ShouldNotContain(n => n.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
        references.ShouldNotContain(n => n.StartsWith("Npgsql", StringComparison.Ordinal));
        references.ShouldNotContain(n => n.StartsWith("Acme.Ticketing.", StringComparison.Ordinal));
    }

    [Fact]
    public void Application_depends_only_on_domain()
    {
        AssertNoViolations(TypesIn(ApplicationAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(@"^Acme\.Ticketing\.(Infrastructure|Api)(\..*)?$"));
        AssertNoViolations(TypesIn(ApplicationAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(EntityFrameworkCore));
        AssertNoViolations(TypesIn(ApplicationAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(AspNetCore));
        AssertNoViolations(TypesIn(ApplicationAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(Npgsql));
    }

    [Fact]
    public void Infrastructure_does_not_depend_on_api()
    {
        AssertNoViolations(TypesIn(InfrastructureAssembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(@"^Acme\.Ticketing\.Api(\..*)?$"));
    }

    [Fact]
    public void Npgsql_is_referenced_only_from_infrastructure()
    {
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly, ApiAssembly })
        {
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(Npgsql));
        }
    }

    /// <summary>
    /// The Redis client stays behind IReadCache in Infrastructure (feature 011, TST-05). The one exception is the SignalR Redis backplane of
    /// live updates (feature 012, INT-07): its package needs a client configuration object, which only <c>LiveSetup</c> in Api builds.
    /// </summary>
    [Fact]
    public void StackExchange_Redis_is_referenced_only_from_infrastructure()
    {
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly })
        {
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(StackExchangeRedis));
            assembly.GetReferencedAssemblies().Select(a => a.Name!)
                .ShouldNotContain(n => n.StartsWith("StackExchange.Redis", StringComparison.Ordinal));
        }

        AssertNoViolations(TypesIn(ApiAssembly).And().DoNotHaveFullNameMatching(@"^Acme\.Ticketing\.Api\.Live\.LiveSetup(\+.*)?$")
            .Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(StackExchangeRedis));
    }

    /// <summary>The IANA time zone database package stays behind ITimeZoneCatalog in Infrastructure (research R42).</summary>
    [Fact]
    public void NodaTime_is_referenced_only_from_infrastructure()
    {
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly, ApiAssembly })
        {
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(NodaTime));
            assembly.GetReferencedAssemblies().Select(a => a.Name!)
                .ShouldNotContain(n => n.StartsWith("NodaTime", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// The payment client's resilience handler (timeout, GET retry, circuit breaker) stays in Infrastructure behind
    /// IPaymentGateway (feature 004 plan.md Constitution Check I, research R58).
    /// </summary>
    [Fact]
    public void Polly_and_http_resilience_are_referenced_only_from_infrastructure()
    {
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly, ApiAssembly })
        {
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(Polly));
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(HttpResilience));
            assembly.GetReferencedAssemblies().Select(a => a.Name!)
                .ShouldNotContain(n => n.StartsWith("Polly", StringComparison.Ordinal) || n.StartsWith("Microsoft.Extensions.Http.Resilience", StringComparison.Ordinal));
        }

        InfrastructureAssembly.GetReferencedAssemblies().Select(a => a.Name!)
            .ShouldContain(n => n.StartsWith("Microsoft.Extensions.Http.Resilience", StringComparison.Ordinal));
    }

    /// <summary>
    /// Jobs are plain application code: the hosting loop (BackgroundService) and its lease handling live in Infrastructure
    /// behind the job ports (feature 005 research R68, R81).
    /// </summary>
    [Fact]
    public void Jobs_in_application_do_not_reference_hosting_and_hosted_services_exist_only_in_infrastructure()
    {
        var hosting = @"^Microsoft\.Extensions\.Hosting(\..*)?$";
        var jobs = Types().That().ResideInNamespaceMatching(@"^Acme\.Ticketing\.Application\.Jobs(\..*)?$");
        AssertNoViolations(jobs.Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(hosting));

        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly })
        {
            assembly.GetTypes().ShouldNotContain(t => typeof(Microsoft.Extensions.Hosting.IHostedService).IsAssignableFrom(t));
        }

        InfrastructureAssembly.GetTypes().ShouldContain(t => typeof(Microsoft.Extensions.Hosting.IHostedService).IsAssignableFrom(t) && !t.IsAbstract);
    }

    [Fact]
    public void Api_reaches_infrastructure_only_from_program()
    {
        var rule = Types().That().ResideInAssembly(ApiAssembly)
            .And().DoNotHaveFullNameMatching(@"^Program(\+.*)?$")
            .Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(@"^Acme\.Ticketing\.Infrastructure(\..*)?$");

        AssertNoViolations(rule);
    }

    /// <summary>
    /// Messaging, mail and SMS provider packages stay behind Application ports in Infrastructure (feature 012, INT-02, INT-06, TST-05):
    /// <c>RabbitMQ.Client</c>, <c>MailKit</c> and <c>AWSSDK.*</c> are referenced only from Infrastructure.
    /// </summary>
    [Fact]
    public void Broker_mail_and_cloud_sdk_packages_are_referenced_only_from_infrastructure()
    {
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly, ApiAssembly })
        {
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(RabbitMq));
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(MailKit));
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(AwsSdk));
            assembly.GetReferencedAssemblies().Select(a => a.Name!).ShouldNotContain(
                n => n.StartsWith("RabbitMQ.Client", StringComparison.Ordinal)
                    || n.StartsWith("MailKit", StringComparison.Ordinal)
                    || n.StartsWith("MimeKit", StringComparison.Ordinal)
                    || n.StartsWith("AWSSDK", StringComparison.Ordinal));
        }

        var infrastructure = InfrastructureAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        infrastructure.ShouldContain(n => n.StartsWith("RabbitMQ.Client", StringComparison.Ordinal));
        infrastructure.ShouldContain(n => n.StartsWith("MailKit", StringComparison.Ordinal));
        infrastructure.ShouldContain(n => n.StartsWith("AWSSDK", StringComparison.Ordinal));

        // The package references themselves: only the Infrastructure project file names them (Operations and the tests get them through it).
        var offenders = new[] { "Domain", "Application", "Api", "Operations" }
            .Where(project => PackageIds(ProjectFile(project)).Any(id => id is "RabbitMQ.Client" or "MailKit" or "MimeKit" || id.StartsWith("AWSSDK.", StringComparison.Ordinal)))
            .ToList();
        offenders.ShouldBeEmpty("Only Acme.Ticketing.Infrastructure.csproj may reference RabbitMQ.Client, MailKit or AWSSDK.*.");
    }

    /// <summary>
    /// SignalR is a web concern (feature 012, INT-07): hub types and the SignalR Redis backplane package live only in Api. Domain, Application
    /// and Infrastructure reference neither. Redis itself: see <see cref="StackExchange_Redis_is_referenced_only_from_infrastructure"/>.
    /// </summary>
    [Fact]
    public void SignalR_hubs_and_the_signalr_redis_package_are_referenced_only_from_api()
    {
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly, InfrastructureAssembly })
        {
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(SignalR));
            assembly.GetReferencedAssemblies().Select(a => a.Name!)
                .ShouldNotContain(n => n.StartsWith("Microsoft.AspNetCore.SignalR", StringComparison.Ordinal));
        }

        foreach (var project in new[] { "Domain", "Application", "Infrastructure", "Operations" })
        {
            PackageIds(ProjectFile(project)).ShouldNotContain(id => id.Contains("SignalR", StringComparison.Ordinal), $"{project} must not reference a SignalR package.");
        }

        PackageIds(ProjectFile("Api")).ShouldContain("Microsoft.AspNetCore.SignalR.StackExchangeRedis");

        // Hub types are written only in Api.
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly, InfrastructureAssembly })
        {
            assembly.GetTypes().ShouldNotContain(t => typeof(Microsoft.AspNetCore.SignalR.Hub).IsAssignableFrom(t));
        }
    }

    /// <summary>
    /// The operations tool <c>ticketing-ops</c> (feature 012 contracts/operations-cli.md) references Application and Infrastructure only, and
    /// no project under <c>src</c> references it. Test projects may (the integration tests run its command classes).
    /// </summary>
    [Fact]
    public void Operations_depends_on_application_and_infrastructure_only_and_nothing_in_src_depends_on_it()
    {
        ProjectReferences(ProjectFile("Operations")).OrderBy(n => n, StringComparer.Ordinal)
            .ShouldBe(["Acme.Ticketing.Application", "Acme.Ticketing.Infrastructure"]);

        var sourceRoot = Path.Combine(RepositoryRoot(), "src");
        var dependents = Directory.GetFiles(sourceRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(file => !Path.GetFileNameWithoutExtension(file).Equals("Acme.Ticketing.Operations", StringComparison.Ordinal))
            .Where(file => ProjectReferences(file).Contains("Acme.Ticketing.Operations"))
            .Select(Path.GetFileName)
            .ToList();
        dependents.ShouldBeEmpty("No project under src may reference Acme.Ticketing.Operations (only test projects may).");

        // The tool never references the web layer, and its types are not used by the layers.
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly, InfrastructureAssembly, ApiAssembly })
        {
            assembly.GetReferencedAssemblies().Select(a => a.Name!).ShouldNotContain("ticketing-ops");
        }

        ProjectReferences(ProjectFile("Operations")).ShouldNotContain("Acme.Ticketing.Api");
    }

    private static string ProjectFile(string project) =>
        Path.Combine(RepositoryRoot(), "src", $"Acme.Ticketing.{project}", $"Acme.Ticketing.{project}.csproj");

    private static IReadOnlyList<string> PackageIds(string projectFile) =>
        [.. XDocument.Load(projectFile).Descendants("PackageReference").Select(e => (string?)e.Attribute("Include") ?? string.Empty)];

    private static IReadOnlyList<string> ProjectReferences(string projectFile) =>
        [.. XDocument.Load(projectFile).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(((string?)e.Attribute("Include") ?? string.Empty).Replace('\\', '/')))];

    internal static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Acme.Ticketing.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (Acme.Ticketing.slnx) not found.");
    }

    private static GivenTypesConjunction TypesIn(Assembly assembly) => Types().That().ResideInAssembly(assembly);

    private static void AssertNoViolations(IArchRule rule)
    {
        var violations = rule.Evaluate(Architecture).Where(r => !r.Passed).Select(r => r.Description).ToList();
        violations.ShouldBeEmpty($"Architecture rule violated: {rule.Description}");
    }
}
