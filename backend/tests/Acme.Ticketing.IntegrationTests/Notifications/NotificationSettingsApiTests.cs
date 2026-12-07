using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.IntegrationTests.Infrastructure;

namespace Acme.Ticketing.IntegrationTests.Notifications;

/// <summary>Feature 012 US4 scenarios 2 and 4 (T092): the organizer's notification settings through the API.</summary>
public sealed class NotificationSettingsApiTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string Url = "/api/v1/notification-settings";

    private static object Body(bool enabled = true, string? replyTo = "support@organizer.example", string? senderName = "Acme Events", long? version = 0, bool sms = false) => new
    {
        enabled,
        language = "en",
        senderName,
        replyTo,
        smsSenderId = "ACME",
        attendeeConfirmations = new { email = true, sms },
        version,
    };

    private async Task<JsonNode> AuditAsync(string action)
    {
        var response = await Client.GetAsync($"/api/v1/audit-records?action={action}&pageSize=100");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await ReadJsonAsync(response))["data"]!;
    }

    [Fact]
    public async Task Get_returns_the_defaults_in_the_envelope_when_nothing_is_stored()
    {
        var response = await Client.GetAsync(Url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await ReadJsonAsync(response);
        json["meta"].ShouldNotBeNull();
        var data = json["data"]!;
        data["enabled"]!.GetValue<bool>().ShouldBeFalse();
        data["language"]!.GetValue<string>().ShouldBe("en");
        data["version"]!.GetValue<long>().ShouldBe(0);
        data["attendeeConfirmations"]!["email"]!.GetValue<bool>().ShouldBeTrue();
        data["attendeeConfirmations"]!["sms"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task Put_creates_then_replaces_and_get_returns_the_stored_settings()
    {
        var created = await Client.PutAsJsonAsync(Url, Body());

        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        var first = (await ReadJsonAsync(created))["data"]!;
        first["enabled"]!.GetValue<bool>().ShouldBeTrue();
        first["senderName"]!.GetValue<string>().ShouldBe("Acme Events");
        first["replyTo"]!.GetValue<string>().ShouldBe("support@organizer.example");
        first["smsSenderId"]!.GetValue<string>().ShouldBe("ACME");
        var version = first["version"]!.GetValue<long>();
        version.ShouldBeGreaterThan(0);

        var replaced = await Client.PutAsJsonAsync(Url, Body(enabled: false, replyTo: null, senderName: "Renamed", version: version, sms: true));

        replaced.StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = (await ReadJsonAsync(replaced))["data"]!;
        second["version"]!.GetValue<long>().ShouldBe(version + 1);
        second["replyTo"].ShouldBeNull();
        var read = (await ReadJsonAsync(await Client.GetAsync(Url)))["data"]!;
        read["enabled"]!.GetValue<bool>().ShouldBeFalse();
        read["senderName"]!.GetValue<string>().ShouldBe("Renamed");
        read["attendeeConfirmations"]!["sms"]!.GetValue<bool>().ShouldBeTrue();
        read["version"]!.GetValue<long>().ShouldBe(version + 1);
    }

    [Fact]
    public async Task A_stale_version_is_409_and_nothing_changes()
    {
        var version = (await ReadJsonAsync(await Client.PutAsJsonAsync(Url, Body())))["data"]!["version"]!.GetValue<long>();
        (await Client.PutAsJsonAsync(Url, Body(senderName: "Second", version: version))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var stale = await Client.PutAsJsonAsync(Url, Body(senderName: "Third", version: version));

        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await ReadJsonAsync(stale);
        problem["status"]!.GetValue<int>().ShouldBe(409);
        problem["detail"]!.GetValue<string>().ShouldContain("changed by someone else");
        (await ReadJsonAsync(await Client.GetAsync(Url)))["data"]!["senderName"]!.GetValue<string>().ShouldBe("Second");
    }

    [Fact]
    public async Task Creating_with_a_version_when_none_is_stored_is_409()
    {
        (await Client.PutAsJsonAsync(Url, Body(version: 4))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_absent_version_creates_when_none_is_stored()
    {
        (await Client.PutAsJsonAsync(Url, Body(version: null))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_invalid_body_is_400_with_a_field_error_for_each_broken_rule()
    {
        var response = await Client.PutAsJsonAsync(Url, new
        {
            enabled = true,
            language = "xx",
            senderName = new string('a', 101),
            replyTo = "not-an-email",
            smsSenderId = "1AB",
            attendeeConfirmations = new { email = true, sms = false },
            version = 0,
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await ReadJsonAsync(response))["errors"]!.AsObject().Select(e => e.Key).ToList();
        errors.ShouldBe(["language", "senderName", "replyTo", "smsSenderId"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_missing_member_is_400_naming_it()
    {
        var response = await Client.PutAsJsonAsync(Url, new { language = "en" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await ReadJsonAsync(response))["errors"]!.AsObject().Select(e => e.Key).ToList();
        errors.ShouldContain("enabled");
        errors.ShouldContain("attendeeConfirmations");
    }

    [Fact]
    public async Task Each_save_writes_one_audit_record_naming_the_user_and_the_changed_fields_with_the_reply_to_masked()
    {
        var version = (await ReadJsonAsync(await Client.PutAsJsonAsync(Url, Body())))["data"]!["version"]!.GetValue<long>();
        await Client.PutAsJsonAsync(Url, Body(enabled: false, replyTo: "billing@organizer.example", version: version));

        var records = (await AuditAsync("notification-settings.updated")).AsArray();

        records.Count.ShouldBe(2);
        foreach (var record in records)
        {
            record!["actor"]!["id"]!.GetValue<string>().ShouldBe(DefaultUserId);
            record["itemType"]!.GetValue<string>().ShouldBe("notification-settings");
        }

        var update = records.Select(r => r!).Single(r => r["changes"]!.AsArray().Any(c => c!["field"]!.GetValue<string>() == "enabled" && c["newValue"]!.GetValue<string>() == "false"));
        var fields = update["changes"]!.AsArray().Select(c => c!["field"]!.GetValue<string>()).ToList();
        fields.ShouldBe(["enabled", "replyTo"], ignoreOrder: true);
        var text = update.ToJsonString() + records.ToJsonString();
        text.ShouldNotContain("support@organizer.example");
        text.ShouldNotContain("billing@organizer.example");
        text.ShouldContain("s***@o***.example");
        text.ShouldContain("b***@o***.example");
    }

    [Fact]
    public async Task Another_organizer_sees_only_its_own_settings()
    {
        await Client.PutAsJsonAsync(Url, Body(senderName: "Organizer A only"));
        using var otherAdmin = ClientWithToken(TestTokens.AdminOf(TestData.OrganizerB));

        var other = (await ReadJsonAsync(await otherAdmin.GetAsync(Url)))["data"]!;

        other["version"]!.GetValue<long>().ShouldBe(0);
        other["senderName"].ShouldBeNull();
        var created = await otherAdmin.PutAsJsonAsync(Url, Body(senderName: "Organizer B", version: 0));
        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJsonAsync(await Client.GetAsync(Url)))["data"]!["senderName"]!.GetValue<string>().ShouldBe("Organizer A only");
    }
}
