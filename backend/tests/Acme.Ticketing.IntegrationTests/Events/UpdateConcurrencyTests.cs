using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Events;

/// <summary>US4-3, SC-003, DAT-04: two simultaneous updates with the same version → exactly one wins.</summary>
public sealed class UpdateConcurrencyTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const int Iterations = 50;

    [Fact]
    public async Task Exactly_one_of_two_racing_updates_succeeds_every_time()
    {
        var start = DateTimeOffset.UtcNow.AddDays(30);

        for (var i = 0; i < Iterations; i++)
        {
            var id = (await CreateEventAsync(title: $"Race {i}"))["id"]!.GetValue<Guid>();
            using var gate = new SemaphoreSlim(0, 2);

            async Task<HttpStatusCode> UpdateAsync(string title)
            {
                await gate.WaitAsync();
                using var response = await Client.PutAsJsonAsync(
                    $"/api/v1/events/{id}",
                    new { title, startsAt = start, endsAt = start.AddHours(2), version = 1 });
                return response.StatusCode;
            }

            var first = Task.Run(() => UpdateAsync("Writer A"));
            var second = Task.Run(() => UpdateAsync("Writer B"));
            gate.Release(2);
            var statuses = await Task.WhenAll(first, second);

            statuses.Order().ToArray().ShouldBe(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, $"iteration {i}");
            var row = await TestData.ReadEventAsync(Factory.ConnectionString, id);
            row!.Version.ShouldBe(2, $"iteration {i}");
            row.Title.ShouldBeOneOf("Writer A", "Writer B");
        }
    }

    /// <summary>FR-027, clarification Q1: identical values still count as a versioned write.</summary>
    [Fact]
    public async Task Exactly_one_of_two_racing_unchanged_value_updates_succeeds_every_time()
    {
        for (var i = 0; i < Iterations; i++)
        {
            var created = await CreateEventAsync(title: $"Unchanged race {i}");
            var id = created["id"]!.GetValue<Guid>();
            var body = UpdateEventTests.UnchangedBody(created, version: 1);
            using var gate = new SemaphoreSlim(0, 2);

            async Task<HttpStatusCode> UpdateAsync()
            {
                await gate.WaitAsync();
                using var response = await Client.PutAsJsonAsync($"/api/v1/events/{id}", body);
                return response.StatusCode;
            }

            var first = Task.Run(UpdateAsync);
            var second = Task.Run(UpdateAsync);
            gate.Release(2);
            var statuses = await Task.WhenAll(first, second);

            statuses.Order().ToArray().ShouldBe(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, $"iteration {i}");
            (await TestData.ReadEventAsync(Factory.ConnectionString, id))!.Version.ShouldBe(2, $"iteration {i}");
        }
    }
}
