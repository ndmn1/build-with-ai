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

    /// <summary>The Redis client stays behind IReadCache in Infrastructure (feature 011, TST-05).</summary>
    [Fact]
    public void StackExchange_Redis_is_referenced_only_from_infrastructure()
    {
        foreach (var assembly in new[] { DomainAssembly, ApplicationAssembly, ApiAssembly })
        {
            AssertNoViolations(TypesIn(assembly).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(StackExchangeRedis));
            assembly.GetReferencedAssemblies().Select(a => a.Name!)
                .ShouldNotContain(n => n.StartsWith("StackExchange.Redis", StringComparison.Ordinal));
        }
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

    private static GivenTypesConjunction TypesIn(Assembly assembly) => Types().That().ResideInAssembly(assembly);

    private static void AssertNoViolations(IArchRule rule)
    {
        var violations = rule.Evaluate(Architecture).Where(r => !r.Passed).Select(r => r.Description).ToList();
        violations.ShouldBeEmpty($"Architecture rule violated: {rule.Description}");
    }
}
