using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Audit;

/// <summary>
/// US4-1 to US4-5, SC-103 (FR-114, FR-115): every successful event create, update and delete leaves exactly one
/// audit record, in the same transaction as the change; refused, invalid and losing requests leave none.
/// </summary>
public sealed class AuditTrailTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const int RaceIterations = 20;

    private HttpClient Ada => ClientFor("ada", TestData.OrganizerA, [TestTokens.EventManager], "Ada Lovelace");

    [Fact]
    public async Task Create_writes_one_record_with_the_actor_action_item_time_outcome_and_correlation_id()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/events") { Content = JsonContent.Create(NewEvent("Spring Jazz Night")) };
        request.Headers.Add("X-Correlation-ID", "audit-create-1");

        var response = await Ada.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await ReadJsonAsync(response))["data"]!["id"]!.GetValue<Guid>();
        var record = (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id)).ShouldHaveSingleItem();
        record.TenantId.ShouldBe(TestData.OrganizerA);
        record.ActorId.ShouldBe("ada");
        record.ActorName.ShouldBe("Ada Lovelace");
        record.Action.ShouldBe("event.created");
        record.ItemType.ShouldBe("event");
        record.ItemId.ShouldBe(id);
        record.Outcome.ShouldBe("Succeeded");
        record.CorrelationId.ShouldBe("audit-create-1");
        CorrelationIdOf(response).ShouldBe("audit-create-1");
        record.OccurredAt.ShouldBeInRange(before, DateTimeOffset.UtcNow.AddSeconds(1));
        record.Changes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Update_writes_one_record_listing_each_changed_field_with_old_and_new_api_values()
    {
        var created = await CreateAsync(Ada, "Spring Jazz Night", description: "An evening of live jazz.");
        var id = created["id"]!.GetValue<Guid>();
        var oldStart = created["startsAt"]!.GetValue<string>();
        var newStart = new DateTimeOffset(2031, 3, 1, 12, 0, 0, TimeSpan.Zero);

        var response = await Ada.PutAsJsonAsync($"/api/v1/events/{id}", new
        {
            title = "Spring Jazz & Blues Night",
            description = "An evening of live jazz.",
            startsAt = new DateTimeOffset(2031, 3, 1, 19, 0, 0, TimeSpan.FromHours(7)),
            endsAt = newStart.AddHours(3),
            version = 1,
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var records = await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id);
        records.Select(r => r.Action).ShouldBe(["event.created", "event.updated"]);
        var update = records[1];
        update.ActorId.ShouldBe("ada");
        update.CorrelationId.ShouldBe(CorrelationIdOf(response));
        update.Changes.Select(c => c.Field).ShouldBe(["endsAt", "startsAt", "title"], ignoreOrder: true);
        update.Changes.Single(c => c.Field == "title").ShouldBe(new AuditChangeRow("title", "Spring Jazz Night", "Spring Jazz & Blues Night"));
        var startsAt = update.Changes.Single(c => c.Field == "startsAt");
        startsAt.OldValue!.ShouldMatch(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{6}Z$");
        DateTimeOffset.Parse(startsAt.OldValue!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(DateTimeOffset.Parse(oldStart, System.Globalization.CultureInfo.InvariantCulture));
        startsAt.NewValue.ShouldBe("2031-03-01T12:00:00.000000Z");
    }

    [Fact]
    public async Task Clearing_a_field_records_null_as_the_new_value()
    {
        var created = await CreateAsync(Ada, "Spring Jazz Night", description: "An evening of live jazz.");
        var id = created["id"]!.GetValue<Guid>();

        (await Ada.PutAsJsonAsync($"/api/v1/events/{id}", UnchangedBody(created, description: null))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var update = (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id))[1];
        update.Changes.ShouldBe([new AuditChangeRow("description", "An evening of live jazz.", null)]);
    }

    [Fact]
    public async Task An_update_that_changes_nothing_still_writes_one_record_with_no_changes()
    {
        var created = await CreateAsync(Ada, "Spring Jazz Night");
        var id = created["id"]!.GetValue<Guid>();

        (await Ada.PutAsJsonAsync($"/api/v1/events/{id}", UnchangedBody(created, created["description"]?.GetValue<string>()))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var records = await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id);
        records.Select(r => r.Action).ShouldBe(["event.created", "event.updated"]);
        records[1].Changes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Delete_writes_one_record_with_no_changes()
    {
        var id = (await CreateAsync(Ada, "Spring Jazz Night"))["id"]!.GetValue<Guid>();
        var grace = ClientFor("grace", TestData.OrganizerA, [TestTokens.OrganizerAdmin], "Grace Hopper");

        (await grace.DeleteAsync($"/api/v1/events/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var records = await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id);
        records.Select(r => r.Action).ShouldBe(["event.created", "event.deleted"]);
        records[1].ActorId.ShouldBe("grace");
        records[1].ActorName.ShouldBe("Grace Hopper");
        records[1].Changes.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_credential_without_a_display_name_stores_no_actor_name()
    {
        var anonymousName = ClientFor("no-name", TestData.OrganizerA, [TestTokens.EventManager]);

        var id = (await CreateAsync(anonymousName, "Nameless"))["id"]!.GetValue<Guid>();

        var record = (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id)).ShouldHaveSingleItem();
        record.ActorId.ShouldBe("no-name");
        record.ActorName.ShouldBeNull();
    }

    [Fact]
    public async Task Refused_invalid_missing_and_stale_requests_write_no_record()
    {
        var created = await CreateAsync(Ada, "Existing");
        var id = created["id"]!.GetValue<Guid>();
        var baseline = await TestData.CountAuditRecordsAsync(Factory.ConnectionString);
        var door = ClientFor("dora", TestData.OrganizerA, [TestTokens.DoorStaff]);
        var start = DateTimeOffset.UtcNow.AddDays(10);

        (await AnonymousClient.PostAsJsonAsync("/api/v1/events", NewEvent("x"))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await door.PostAsJsonAsync("/api/v1/events", NewEvent("x"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Ada.PostAsJsonAsync("/api/v1/events", new { title = " ", startsAt = start, endsAt = start })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Ada.DeleteAsync($"/api/v1/events/{Guid.CreateVersion7()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Ada.PutAsJsonAsync($"/api/v1/events/{id}", UnchangedBody(created, null) with { Version = 7 })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(baseline);
    }

    [Fact]
    public async Task Of_two_racing_updates_only_the_winner_leaves_a_record()
    {
        for (var i = 0; i < RaceIterations; i++)
        {
            var created = await CreateAsync(Ada, $"Race {i}");
            var id = created["id"]!.GetValue<Guid>();
            using var gate = new SemaphoreSlim(0, 2);

            async Task<HttpStatusCode> UpdateAsync(string title)
            {
                await gate.WaitAsync();
                using var response = await Ada.PutAsJsonAsync($"/api/v1/events/{id}", UnchangedBody(created, null) with { Title = title });
                return response.StatusCode;
            }

            var first = Task.Run(() => UpdateAsync("Writer A"));
            var second = Task.Run(() => UpdateAsync("Writer B"));
            gate.Release(2);
            var statuses = await Task.WhenAll(first, second);

            statuses.Order().ToArray().ShouldBe([HttpStatusCode.OK, HttpStatusCode.Conflict], $"iteration {i}");
            var records = await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id);
            records.Select(r => r.Action).ShouldBe(["event.created", "event.updated"], $"iteration {i}");
            var stored = (await TestData.ReadEventAsync(Factory.ConnectionString, id))!.Title;
            records[1].Changes.Single(c => c.Field == "title").NewValue.ShouldBe(stored, $"iteration {i}");
        }
    }

    [Fact]
    public async Task Of_two_racing_deletes_only_the_winner_leaves_a_record()
    {
        for (var i = 0; i < RaceIterations; i++)
        {
            var id = (await CreateAsync(Ada, $"Delete race {i}"))["id"]!.GetValue<Guid>();
            using var gate = new SemaphoreSlim(0, 2);

            async Task<HttpStatusCode> DeleteAsync()
            {
                await gate.WaitAsync();
                using var response = await Ada.DeleteAsync($"/api/v1/events/{id}");
                return response.StatusCode;
            }

            var first = Task.Run(DeleteAsync);
            var second = Task.Run(DeleteAsync);
            gate.Release(2);
            var statuses = await Task.WhenAll(first, second);

            statuses.Order().ToArray().ShouldBe([HttpStatusCode.NoContent, HttpStatusCode.NotFound], $"iteration {i}");
            (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id)).Select(r => r.Action)
                .ShouldBe(["event.created", "event.deleted"], $"iteration {i}");
        }
    }

    [Fact]
    public async Task When_the_audit_record_cannot_be_stored_the_change_is_not_stored_either()
    {
        // A database rule that refuses exactly the record of a create: the event insert and the record insert
        // share one transaction, so neither may survive.
        await ExecuteAsync("ALTER TABLE audit_records ADD CONSTRAINT ck_test_refuse_created CHECK (action <> 'event.created')");
        try
        {
            var response = await Ada.PostAsJsonAsync("/api/v1/events", NewEvent("Must not exist"));

            ((int)response.StatusCode).ShouldBeGreaterThanOrEqualTo(400);
            (await TestData.CountEventsAsync(Factory.ConnectionString)).ShouldBe(0);
            (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(0);
        }
        finally
        {
            await ExecuteAsync("ALTER TABLE audit_records DROP CONSTRAINT ck_test_refuse_created");
        }
    }

    [Fact]
    public async Task Venue_create_update_and_delete_each_write_one_record()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/venues") { Content = JsonContent.Create(VenueBody("Riverside Hall", 800, null)) };
        request.Headers.Add("X-Correlation-ID", "audit-venue-1");
        var created = await Ada.SendAsync(request);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await ReadJsonAsync(created))["data"]!["id"]!.GetValue<Guid>();

        var updated = await Ada.PutAsJsonAsync($"/api/v1/venues/{id}", VenueBody("Riverside Hall", 900, 1));
        updated.StatusCode.ShouldBe(HttpStatusCode.OK);
        var deleted = await Ada.DeleteAsync($"/api/v1/venues/{id}");
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var records = await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id);
        records.Select(r => r.Action).ShouldBe(["venue.created", "venue.updated", "venue.deleted"]);
        records.ShouldAllBe(r => r.ItemType == "venue" && r.ActorId == "ada" && r.ActorName == "Ada Lovelace" && r.Outcome == "Succeeded");
        ShouldHaveOccurredBetween(records, before, DateTimeOffset.UtcNow.AddSeconds(1));
        records[0].CorrelationId.ShouldBe("audit-venue-1");
        records[1].CorrelationId.ShouldBe(CorrelationIdOf(updated));
        records[2].CorrelationId.ShouldBe(CorrelationIdOf(deleted));
        records[1].Changes.ShouldBe([new AuditChangeRow("capacity", "800", "900")]);
        records[0].Changes.ShouldBeEmpty();
        records[2].Changes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Ticket_type_changes_write_ticket_type_records_with_the_old_and_new_price_and_none_for_the_event()
    {
        var eventId = (await CreateAsync(Ada, "Spring Jazz Night"))["id"]!.GetValue<Guid>();
        var route = $"/api/v1/events/{eventId}/ticket-types";
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var created = await Ada.PostAsJsonAsync(route, TicketTypeBody(25m, "EUR", 300, null));
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await ReadJsonAsync(created))["data"]!["id"]!.GetValue<Guid>();
        var responses = new List<HttpResponseMessage> { created };
        foreach (var (body, version) in new[] { (TicketTypeBody(30m, "EUR", 300, 1), 1), (TicketTypeBody(30m, "EUR", 300, 2), 2), (TicketTypeBody(3000m, "JPY", 250, 3), 3) })
        {
            var updated = await Ada.PutAsJsonAsync($"{route}/{id}", body);
            updated.StatusCode.ShouldBe(HttpStatusCode.OK, $"update to version {version + 1}");
            responses.Add(updated);
        }

        var deleted = await Ada.DeleteAsync($"{route}/{id}");
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        responses.Add(deleted);

        var records = await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id);
        records.Select(r => r.Action).ShouldBe(
            ["ticket-type.created", "ticket-type.updated", "ticket-type.updated", "ticket-type.updated", "ticket-type.deleted"]);
        records.ShouldAllBe(r => r.ItemType == "ticket-type" && r.ActorId == "ada" && r.ActorName == "Ada Lovelace" && r.Outcome == "Succeeded");
        records.Select(r => r.CorrelationId).ShouldBe(responses.Select(CorrelationIdOf));
        ShouldHaveOccurredBetween(records, before, DateTimeOffset.UtcNow.AddSeconds(1));
        records[1].Changes.ShouldBe([new AuditChangeRow("price", "25.00", "30.00")]);
        records[2].Changes.ShouldBeEmpty();
        records[3].Changes.ShouldBe(
            [new AuditChangeRow("price", "30.00", "3000"), new AuditChangeRow("currency", "EUR", "JPY"), new AuditChangeRow("quantity", "300", "250")],
            ignoreOrder: true);

        // Ticket type changes leave the event untouched: its only record is its creation.
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, eventId)).Select(r => r.Action).ShouldBe(["event.created"]);
    }

    [Fact]
    public async Task Setting_changing_and_removing_an_events_venue_is_recorded_on_the_event()
    {
        var first = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "First hall");
        var second = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Second hall");
        var created = await CreateAsync(Ada, "Spring Jazz Night");
        var id = created["id"]!.GetValue<Guid>();

        (await Ada.PutAsJsonAsync($"/api/v1/events/{id}", WithVenue(created, first, 1))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Ada.PutAsJsonAsync($"/api/v1/events/{id}", WithVenue(created, second, 2))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Ada.PutAsJsonAsync($"/api/v1/events/{id}", WithVenue(created, null, 3))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var records = await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, id);
        records.Select(r => r.Action).ShouldBe(["event.created", "event.updated", "event.updated", "event.updated"]);
        records[1].Changes.ShouldBe([new AuditChangeRow("venueId", null, first.ToString())]);
        records[2].Changes.ShouldBe([new AuditChangeRow("venueId", first.ToString(), second.ToString())]);
        records[3].Changes.ShouldBe([new AuditChangeRow("venueId", second.ToString(), null)]);
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, first)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Refused_venue_and_ticket_type_changes_write_no_record()
    {
        var venue = await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Small hall", capacity: 100);
        await TestData.InsertVenueAsync(Factory.ConnectionString, name: "Taken name");
        var eventId = await TestData.InsertEventAsync(Factory.ConnectionString, venueId: venue);
        var ticketType = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, name: "General admission", quantity: 80);
        var ended = await TestData.InsertEventAsync(Factory.ConnectionString, startsAt: DateTimeOffset.UtcNow.AddHours(-5), endsAt: DateTimeOffset.UtcNow.AddHours(-1));
        var route = $"/api/v1/events/{eventId}/ticket-types";
        var door = ClientFor("dora", TestData.OrganizerA, [TestTokens.DoorStaff]);

        (await Ada.PostAsJsonAsync(route, TicketTypeBody(10m, "EUR", 50, null, "VIP"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Ada.PostAsJsonAsync(route, TicketTypeBody(10m, "USD", 1, null, "VIP"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Ada.PostAsJsonAsync(route, TicketTypeBody(10m, "EUR", 1, null, "general admission"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Ada.PutAsJsonAsync($"{route}/{ticketType}", TicketTypeBody(10m, "EUR", 80, 9, "General admission"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Ada.PostAsJsonAsync($"/api/v1/events/{ended}/ticket-types", TicketTypeBody(10m, "EUR", 1, null))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await door.PostAsJsonAsync("/api/v1/venues", VenueBody("Door hall", 10, null))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Ada.PostAsJsonAsync("/api/v1/venues", VenueBody("taken NAME", 10, null))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Ada.PutAsJsonAsync($"/api/v1/venues/{venue}", VenueBody("Small hall", 50, 1))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Ada.PutAsJsonAsync($"/api/v1/venues/{venue}", VenueBody("Small hall", 100, 4))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Ada.DeleteAsync($"/api/v1/venues/{venue}")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(0);
    }

    [Fact]
    public async Task Soft_deleting_an_event_writes_only_the_event_record_and_keeps_its_ticket_types()
    {
        var eventId = (await CreateAsync(Ada, "Spring Jazz Night"))["id"]!.GetValue<Guid>();
        var created = await Ada.PostAsJsonAsync($"/api/v1/events/{eventId}/ticket-types", TicketTypeBody(25m, "EUR", 100, null));
        var ticketType = (await ReadJsonAsync(created))["data"]!["id"]!.GetValue<Guid>();

        (await Ada.DeleteAsync($"/api/v1/events/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, eventId)).Select(r => r.Action).ShouldBe(["event.created", "event.deleted"]);
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, ticketType)).Select(r => r.Action).ShouldBe(["ticket-type.created"]);
        (await TestData.ReadTicketTypeAsync(Factory.ConnectionString, ticketType)).ShouldNotBeNull();
    }

    private static void ShouldHaveOccurredBetween(IEnumerable<AuditRow> records, DateTimeOffset from, DateTimeOffset to)
    {
        foreach (var record in records)
        {
            record.OccurredAt.ShouldBeInRange(from, to, record.Action);
        }
    }

    private static object VenueBody(string name, int capacity, long? version) => new
    {
        name,
        addressLine1 = "Uferstraße 12",
        city = "Berlin",
        country = "DE",
        timeZone = "Europe/Berlin",
        capacity,
        version,
    };

    private static object TicketTypeBody(decimal price, string currency, int quantity, long? version, string name = "General admission") =>
        new { name, price, currency, quantity, version };

    private static object WithVenue(JsonNode created, Guid? venueId, long version) => new
    {
        title = created["title"]!.GetValue<string>(),
        startsAt = created["startsAt"]!.GetValue<DateTimeOffset>(),
        endsAt = created["endsAt"]!.GetValue<DateTimeOffset>(),
        venueId,
        version,
    };

    private static object NewEvent(string title)
    {
        var start = DateTimeOffset.UtcNow.AddDays(30);
        return new { title, startsAt = start, endsAt = start.AddHours(3) };
    }

    private static async Task<JsonNode> CreateAsync(HttpClient client, string title, string? description = null)
    {
        var start = DateTimeOffset.UtcNow.AddDays(30);
        var response = await client.PostAsJsonAsync("/api/v1/events", new { title, description, startsAt = start, endsAt = start.AddHours(3) });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await ReadJsonAsync(response))["data"]!;
    }

    private static UpdateBody UnchangedBody(JsonNode created, string? description) => new(
        created["title"]!.GetValue<string>(),
        description,
        created["startsAt"]!.GetValue<DateTimeOffset>(),
        created["endsAt"]!.GetValue<DateTimeOffset>(),
        created["version"]!.GetValue<long>());

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed record UpdateBody(string Title, string? Description, DateTimeOffset StartsAt, DateTimeOffset EndsAt, long Version);
}
