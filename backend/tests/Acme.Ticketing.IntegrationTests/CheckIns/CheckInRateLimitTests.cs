using System.Net;
using System.Net.Http.Json;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.CheckIns;

/// <summary>
/// FR-518: the check-in action has its own limit per staff member (partition <c>user:&lt;sub&gt;</c>); a refused request is a 429
/// ProblemDetails with <c>Retry-After</c>, records nothing and does not consume its key. Lookups and the list use only the
/// global limit.
/// </summary>
public sealed class CheckInRateLimitTests : IAsyncLifetime
{
    private const int Limit = 2;

    private ApiFactory _factory = null!;
    private Guid _eventId;
    private IReadOnlyList<IssuedTicket> _tickets = [];

    public async ValueTask InitializeAsync()
    {
        _factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["RateLimiting:CheckIn:PermitLimit"] = "2",
                ["RateLimiting:CheckIn:WindowSeconds"] = "60",
            },
        });
        _factory.CreateClient().Dispose();
        await _factory.ResetDatabaseAsync();
        _eventId = await TestData.InsertEventAsync(
            _factory.ConnectionString, title: "Live", startsAt: DateTimeOffset.UtcNow.AddHours(-1), endsAt: DateTimeOffset.UtcNow.AddHours(2));
        var typeId = await TestData.InsertTicketTypeAsync(_factory.ConnectionString, _eventId, quantity: 100);
        var orderId = await OrderTestHelpers.InsertOrderAsync(
            _factory.ConnectionString, TestData.OrganizerA, _eventId, "buyer-1", "paid", [new(typeId, 10, 25.00m, "General admission")], tickets: true);
        _tickets = await ReadTicketsAsync(orderId);
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<IReadOnlyList<IssuedTicket>> ReadTicketsAsync(Guid orderId)
    {
        await using var connection = new Npgsql.NpgsqlConnection(_factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("SELECT id, code FROM tickets WHERE order_id = @o ORDER BY id", connection);
        command.Parameters.AddWithValue("o", orderId);
        var tickets = new List<IssuedTicket>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tickets.Add(new IssuedTicket(reader.GetGuid(0), reader.GetString(1), orderId));
        }

        return tickets;
    }

    private HttpClient Door(string userId) => _factory.CreateClient(TestTokens.DoorStaffUser(userId, null, "Dana Door"));

    private Task<HttpResponseMessage> CheckInAsync(HttpClient client, int ticket, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/events/{_eventId}/check-ins")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { ticketCode = _tickets[ticket].Code }),
        };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    private Task<long> CheckInsAsync() => OrderTestHelpers.ScalarAsync<long>(_factory.ConnectionString, "SELECT count(*) FROM check_ins");

    [Fact]
    public async Task The_request_after_the_limit_is_429_with_retry_after_and_problem_details_and_records_nothing()
    {
        using var door = Door("door-1");
        for (var i = 0; i < Limit; i++)
        {
            (await CheckInAsync(door, i)).StatusCode.ShouldBe(HttpStatusCode.Created, $"request {i + 1}");
        }

        var refused = await CheckInAsync(door, Limit, "key-limited");

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds.ShouldBeInRange(1, 60);
        var problem = await ReadAsync(refused);
        problem["status"]!.GetValue<int>().ShouldBe(429);
        (await CheckInsAsync()).ShouldBe(Limit);
        (await OrderTestHelpers.ScalarAsync<long>(_factory.ConnectionString, "SELECT count(*) FROM idempotency_records WHERE key = 'key-limited'")).ShouldBe(0);
    }

    [Fact]
    public async Task Each_staff_member_has_their_own_partition()
    {
        using var one = Door("door-1");
        using var two = Door("door-2");
        for (var i = 0; i < Limit; i++)
        {
            (await CheckInAsync(one, i)).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        (await CheckInAsync(one, 5)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await CheckInAsync(two, 5)).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Lookups_the_list_and_the_attendance_summary_do_not_use_the_check_in_limit()
    {
        using var door = Door("door-1");
        for (var i = 0; i < Limit; i++)
        {
            (await CheckInAsync(door, i)).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        (await CheckInAsync(door, Limit)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        for (var i = 0; i < 5; i++)
        {
            (await door.PostAsJsonAsync($"/api/v1/events/{_eventId}/ticket-lookups", new { ticketCode = _tickets[0].Code })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await door.GetAsync($"/api/v1/events/{_eventId}/check-ins")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await door.GetAsync($"/api/v1/events/{_eventId}/attendance")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    private static async Task<System.Text.Json.Nodes.JsonNode> ReadAsync(HttpResponseMessage response) =>
        System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
}
