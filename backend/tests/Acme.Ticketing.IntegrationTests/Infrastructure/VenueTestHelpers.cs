using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>Venue requests and raw reads shared by the feature 003 venue, event venue and seeder tests.</summary>
public static class VenueTestHelpers
{
    /// <summary>A valid create body (contracts/venues-api.md Create) with any field replaceable.</summary>
    public static object VenueBody(
        string name = "Riverside Hall",
        string? addressLine1 = "Uferstraße 12",
        string? addressLine2 = null,
        string? city = "Berlin",
        string? region = null,
        string? postalCode = "10115",
        string? country = "de",
        string? timeZone = "europe/berlin",
        int? capacity = 800) =>
        new { name, addressLine1, addressLine2, city, region, postalCode, country, timeZone, capacity };

    /// <summary>A valid update body: the create fields plus <paramref name="version"/>.</summary>
    public static object VenueUpdateBody(
        long? version,
        string name = "Riverside Hall",
        string? city = "Berlin",
        string? country = "DE",
        string? timeZone = "Europe/Berlin",
        int? capacity = 800,
        string? addressLine1 = "Uferstraße 12") =>
        new { name, addressLine1, addressLine2 = (string?)null, city, region = (string?)null, postalCode = "10115", country, timeZone, capacity, version };

    /// <summary>Creates a venue through the API and returns its <c>data</c>; fails the test on anything but 201.</summary>
    public static async Task<JsonNode> CreateVenueAsync(this HttpClient client, string name = "Riverside Hall", int capacity = 800, string city = "Berlin")
    {
        var response = await client.PostAsJsonAsync("/api/v1/venues", VenueBody(name: name, capacity: capacity, city: city));
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!;
    }

    /// <summary>Runs <paramref name="sql"/> past every filter and maps each row.</summary>
    public static async Task<List<T>> QueryAsync<T>(string connectionString, string sql, Func<NpgsqlDataReader, T> map, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(map(reader));
        }

        return rows;
    }
}
