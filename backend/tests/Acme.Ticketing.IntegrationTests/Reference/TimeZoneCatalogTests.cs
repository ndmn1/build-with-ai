using Acme.Ticketing.Application.Abstractions;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Reference;

/// <summary>Research R42: the registered catalog resolves IANA IDs ignoring case, without OS time zone data.</summary>
public sealed class TimeZoneCatalogTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory = factory;

    private ITimeZoneCatalog Catalog => _factory.Services.GetRequiredService<ITimeZoneCatalog>();

    [Theory]
    [InlineData("europe/berlin", "Europe/Berlin")]
    [InlineData("Europe/Berlin", "Europe/Berlin")]
    [InlineData(" EUROPE/AMSTERDAM ", "Europe/Amsterdam")]
    [InlineData("UTC", "UTC")]
    [InlineData("america/argentina/buenos_aires", "America/Argentina/Buenos_Aires")]
    public void Known_ids_resolve_to_the_databases_spelling(string input, string expected)
    {
        Catalog.TryGetCanonicalId(input, out var canonical).ShouldBeTrue();
        canonical.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Mars/Base")]
    [InlineData("Europe/Berlinn")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Unknown_blank_and_null_input_is_refused(string? input)
    {
        Catalog.TryGetCanonicalId(input, out var canonical).ShouldBeFalse();
        canonical.ShouldBeEmpty();
    }

    [Fact]
    public void The_catalog_is_a_singleton()
    {
        _factory.Services.GetRequiredService<ITimeZoneCatalog>().ShouldBeSameAs(Catalog);
    }
}
