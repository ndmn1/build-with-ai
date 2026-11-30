using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>
/// TST-04, FR-113, SC-102 (research R36): every endpoint is either public on purpose or bound to a permission
/// policy, and every protected operation refuses no credential (401), a credential without the permission (403)
/// and another organizer's item (404). A new endpoint fails <see cref="Every_endpoint_is_public_or_bound_to_a_permission_and_listed_in_the_matrix"/>
/// until it is added to <see cref="Operations"/>, so the three checks cover it too.
/// </summary>
public sealed class AuthorizationMatrixTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    /// <summary>Every protected operation: method, route template (as a test sends it) and permission.</summary>
    private static readonly (string Method, string Path, string Permission)[] Operations =
    [
        ("GET", "/api/v1/events", Permissions.EventsRead),
        ("GET", "/api/v1/events/{id}", Permissions.EventsRead),
        ("POST", "/api/v1/events", Permissions.EventsWrite),
        ("PUT", "/api/v1/events/{id}", Permissions.EventsWrite),
        ("DELETE", "/api/v1/events/{id}", Permissions.EventsWrite),
        ("GET", "/api/v1/audit-records", Permissions.AuditRead),
    ];

    public static TheoryData<string, string, string> ProtectedOperations
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (var (method, path, permission) in Operations)
            {
                data.Add(method, path, permission);
            }

            return data;
        }
    }

    /// <summary>Public on purpose (contracts/security-http.md "Credential").</summary>
    private static readonly string[] PublicRoutes = ["health/live", "health/ready"];

    [Fact]
    public void Every_endpoint_is_public_or_bound_to_a_permission_and_listed_in_the_matrix()
    {
        var endpoints = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => !IsTestOnly(e))
            .ToList();
        endpoints.ShouldNotBeEmpty();

        var found = new HashSet<(string, string, string)>();
        foreach (var endpoint in endpoints)
        {
            var route = Normalize(endpoint.RoutePattern.RawText);
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            {
                PublicRoutes.ShouldContain(route, $"{endpoint.DisplayName} is public but not on the public list");
                continue;
            }

            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).Where(p => p is not null).ToList();
            var permission = policies.ShouldHaveSingleItem($"{endpoint.DisplayName} has no permission policy");
            Permissions.All.ShouldContain(permission!, $"{endpoint.DisplayName} uses an unknown policy");

            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];
            foreach (var method in methods)
            {
                found.Add((method, $"/{route}", permission!));
            }
        }

        found.ShouldBe(Operations, ignoreOrder: true);
    }

    [Theory]
    [MemberData(nameof(ProtectedOperations))]
    public async Task No_credential_gets_401(string method, string path, string permission)
    {
        _ = permission;
        var item = await ExistingItemAsync(path, TestData.OrganizerA);

        using var request = Request(method, path, item);
        var response = await AnonymousClient.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(ProtectedOperations))]
    public async Task A_credential_without_the_permission_gets_403(string method, string path, string permission)
    {
        var item = await ExistingItemAsync(path, TestData.OrganizerA);

        // No role at all, and the strongest role that still lacks this permission.
        var lacking = Roles.All.Where(role => !RolePermissions.For([role]).Contains(permission))
            .OrderByDescending(role => RolePermissions.For([role]).Count)
            .Take(1)
            .Select(role => new[] { role })
            .Prepend([]);
        foreach (var roles in lacking)
        {
            var client = ClientFor("lacking", TestData.OrganizerA, roles);
            using var request = Request(method, path, item);

            (await client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"roles: [{string.Join(", ", roles)}]");
        }
    }

    [Theory]
    [MemberData(nameof(ProtectedOperations))]
    public async Task Another_organizers_item_gets_404(string method, string path, string permission)
    {
        _ = permission;
        if (!path.Contains("{id}", StringComparison.Ordinal))
        {
            // A collection route has no item to protect; isolation of lists is in TenantIsolationTests.
            return;
        }

        var item = await ExistingItemAsync(path, TestData.OrganizerA);
        var adminB = ClientFor("bob", TestData.OrganizerB, [TestTokens.OrganizerAdmin]);

        using var request = Request(method, path, item);
        (await adminB.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task<Guid> ExistingItemAsync(string path, Guid organizer) =>
        path.StartsWith("/api/v1/events", StringComparison.Ordinal)
            ? await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: organizer)
            : Guid.CreateVersion7();

    private static HttpRequestMessage Request(string method, string path, Guid item)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path.Replace("{id}", item.ToString(), StringComparison.Ordinal));
        if (method is "POST" or "PUT")
        {
            var start = DateTimeOffset.UtcNow.AddDays(10);
            request.Content = JsonContent.Create(new { title = "Matrix", startsAt = start, endsAt = start.AddHours(1), version = 1 });
        }

        return request;
    }

    /// <summary>Endpoints that exist only in the test host (research R36).</summary>
    private static bool IsTestOnly(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.Assembly == typeof(AuthorizationMatrixTests).Assembly;

    /// <summary><c>api/v{version:apiVersion}/events/{id:guid}</c> → <c>api/v1/events/{id}</c>.</summary>
    private static string Normalize(string? template) =>
        System.Text.RegularExpressions.Regex.Replace(
            (template ?? string.Empty).Trim('/').Replace("v{version:apiVersion}", "v1", StringComparison.Ordinal),
            @"\{(\w+):[^}]+\}",
            "{$1}");
}
