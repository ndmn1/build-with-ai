using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Events;

/// <summary>US5-1 to US5-3, SC-004; contracts/events-api.md Delete.</summary>
public sealed class DeleteEventTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Delete_returns_204_and_keeps_the_row_as_deleted()
    {
        var id = (await CreateEventAsync())["id"]!.GetValue<Guid>();

        var response = await Client.DeleteAsync($"/api/v1/events/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await response.Content.ReadAsByteArrayAsync()).ShouldBeEmpty();
        var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
        row.ShouldNotBeNull();
        row.IsDeleted.ShouldBeTrue();
        row.DeletedAt.ShouldNotBeNull();
        row.DeletedAt.Value.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-1));
        row.DeletedBy.ShouldBe(DefaultUserId);
        row.Version.ShouldBe(2);
        row.TenantId.ShouldBe(ApiFactory.DefaultTenantId);
    }

    [Fact]
    public async Task A_deleted_event_is_gone_from_every_read_update_and_delete()
    {
        var kept = (await CreateEventAsync(title: "Kept"))["id"]!.GetValue<Guid>();
        var id = (await CreateEventAsync(title: "Removed"))["id"]!.GetValue<Guid>();
        (await Client.DeleteAsync($"/api/v1/events/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var afterDelete = await TestData.ReadEventAsync(Factory.ConnectionString, id);

        await GetEventTests.ShouldBeNotFoundAsync(await Client.GetAsync($"/api/v1/events/{id}"));

        var start = DateTimeOffset.UtcNow.AddDays(9);
        await GetEventTests.ShouldBeNotFoundAsync(await Client.PutAsJsonAsync(
            $"/api/v1/events/{id}", new { title = "Back?", startsAt = start, endsAt = start.AddHours(1), version = 2 }));

        await GetEventTests.ShouldBeNotFoundAsync(await Client.DeleteAsync($"/api/v1/events/{id}"));
        (await TestData.ReadEventAsync(Factory.ConnectionString, id)).ShouldBe(afterDelete);

        var list = await ReadJsonAsync(await Client.GetAsync("/api/v1/events"));
        list["data"]!.AsArray().Select(e => e!["id"]!.GetValue<Guid>()).ShouldBe([kept]);
        list["meta"]!["totalCount"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public async Task Unknown_malformed_and_foreign_ids_return_404()
    {
        var foreign = await TestData.InsertEventAsync(Factory.ConnectionString, tenantId: TestData.OtherTenantId);

        foreach (var path in new[] { Guid.CreateVersion7().ToString(), "not-a-guid", foreign.ToString() })
        {
            await GetEventTests.ShouldBeNotFoundAsync(await Client.DeleteAsync($"/api/v1/events/{path}"));
        }

        (await TestData.ReadEventAsync(Factory.ConnectionString, foreign))!.IsDeleted.ShouldBeFalse();
    }
}
