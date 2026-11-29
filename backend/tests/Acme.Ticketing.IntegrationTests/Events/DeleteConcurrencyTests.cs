using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Events;

/// <summary>
/// FR-028, FR-014, US5-3; contracts/events-api.md Delete: a delete ignores concurrent changes, so it
/// only ever returns 204 or 404, never 409.
/// </summary>
public sealed class DeleteConcurrencyTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const int Iterations = 50;

    [Fact]
    public async Task Of_two_racing_deletes_one_returns_204_and_the_other_404_every_time()
    {
        for (var i = 0; i < Iterations; i++)
        {
            var id = (await CreateEventAsync(title: $"Delete race {i}"))["id"]!.GetValue<Guid>();
            using var gate = new SemaphoreSlim(0, 2);

            async Task<HttpStatusCode> DeleteAsync()
            {
                await gate.WaitAsync();
                using var response = await Client.DeleteAsync($"/api/v1/events/{id}");
                return response.StatusCode;
            }

            var first = Task.Run(DeleteAsync);
            var second = Task.Run(DeleteAsync);
            gate.Release(2);
            var statuses = await Task.WhenAll(first, second);

            statuses.Order().ToArray().ShouldBe(new[] { HttpStatusCode.NoContent, HttpStatusCode.NotFound }, $"iteration {i}");
            var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
            row!.IsDeleted.ShouldBeTrue($"iteration {i}");
            row.Version.ShouldBe(2, $"iteration {i}");
        }
    }

    [Fact]
    public async Task A_delete_racing_an_update_always_returns_204_and_the_event_ends_up_deleted()
    {
        var start = DateTimeOffset.UtcNow.AddDays(30);

        for (var i = 0; i < Iterations; i++)
        {
            var id = (await CreateEventAsync(title: $"Update-delete race {i}"))["id"]!.GetValue<Guid>();
            using var gate = new SemaphoreSlim(0, 2);

            async Task<HttpStatusCode> UpdateAsync()
            {
                await gate.WaitAsync();
                using var response = await Client.PutAsJsonAsync(
                    $"/api/v1/events/{id}",
                    new { title = "Updated", startsAt = start, endsAt = start.AddHours(2), version = 1 });
                return response.StatusCode;
            }

            async Task<HttpStatusCode> DeleteAsync()
            {
                await gate.WaitAsync();
                using var response = await Client.DeleteAsync($"/api/v1/events/{id}");
                return response.StatusCode;
            }

            var update = Task.Run(UpdateAsync);
            var delete = Task.Run(DeleteAsync);
            gate.Release(2);
            var updateStatus = await update;
            var deleteStatus = await delete;

            deleteStatus.ShouldBe(HttpStatusCode.NoContent, $"iteration {i}");
            updateStatus.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.Conflict);
            var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
            row!.IsDeleted.ShouldBeTrue($"iteration {i}");
            row.Version.ShouldBe(updateStatus == HttpStatusCode.OK ? 3 : 2, $"iteration {i}");
        }
    }
}
