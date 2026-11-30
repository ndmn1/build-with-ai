using Acme.Ticketing.Application.Identity;

namespace Acme.Ticketing.UnitTests.Application.Identity;

/// <summary>data-model.md ITenantContext.TenantId, ITenantContext.HasTenant and TenantContext (research R26).</summary>
public sealed class TenantContextTests
{
    private static readonly Guid OrganizerId = Guid.Parse("0193f1d2-0000-7000-8000-000000000001");

    [Fact]
    public void Has_no_tenant_and_fails_closed_until_one_is_set()
    {
        var tenant = new TenantContext();

        tenant.HasTenant.ShouldBeFalse();
        Should.Throw<TenantNotResolvedException>(() => tenant.TenantId);
    }

    [Fact]
    public void Use_sets_the_tenant()
    {
        var tenant = new TenantContext();

        tenant.Use(OrganizerId);

        tenant.HasTenant.ShouldBeTrue();
        tenant.TenantId.ShouldBe(OrganizerId);
    }

    [Fact]
    public void A_second_use_in_the_same_scope_throws_and_keeps_the_first_tenant()
    {
        var tenant = new TenantContext();
        tenant.Use(OrganizerId);

        Should.Throw<InvalidOperationException>(() => tenant.Use(Guid.CreateVersion7()));

        tenant.TenantId.ShouldBe(OrganizerId);
    }

    [Fact]
    public void The_empty_guid_is_refused()
    {
        var tenant = new TenantContext();

        Should.Throw<ArgumentException>(() => tenant.Use(Guid.Empty));
        tenant.HasTenant.ShouldBeFalse();
    }

    [Fact]
    public void The_exception_says_no_organizer_was_resolved()
    {
        var exception = new TenantNotResolvedException();

        exception.Message.ShouldContain("organizer");
        new TenantNotResolvedException("custom").Message.ShouldBe("custom");
        new TenantNotResolvedException("custom", new InvalidOperationException()).InnerException.ShouldBeOfType<InvalidOperationException>();
    }
}
