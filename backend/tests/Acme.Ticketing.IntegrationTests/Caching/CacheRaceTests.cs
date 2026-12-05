using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Caching;

/// <summary>FR-1112, research R99, R110: a read held between its database load and its store cannot keep its old answer when a write completes meanwhile.</summary>
public sealed class CacheRaceTests : CacheTestBase
{
    [Fact]
    public async Task A_read_that_raced_an_update_does_not_leave_its_old_answer_in_the_cache()
    {
        var created = await CreateEventAsync(Admin, "Old title");
        var id = created["id"]!.GetValue<Guid>();
        var held = Queries.HoldNext("FROM events");

        var slowRead = Task.Run(() => Admin.GetAsync($"/api/v1/events/{id}"));
        await held.WaitAsync(TimeSpan.FromSeconds(20));
        var start = DateTimeOffset.UtcNow.AddDays(40);
        (await Admin.PutAsJsonAsync($"/api/v1/events/{id}", new { title = "New title", description = (string?)null, startsAt = start, endsAt = start.AddHours(2), version = created["version"]!.GetValue<long>(), venueId = (Guid?)null })).EnsureSuccessStatusCode();
        Queries.ReleaseHeld();
        var raced = await DataAsync(await slowRead);

        raced["title"]!.GetValue<string>().ShouldBe("Old title"); // it read before the write; allowed, but it must not stay
        for (var i = 0; i < 3; i++)
        {
            (await DataAsync(await Admin.GetAsync($"/api/v1/events/{id}")))["title"]!.GetValue<string>().ShouldBe("New title");
        }
    }
}
