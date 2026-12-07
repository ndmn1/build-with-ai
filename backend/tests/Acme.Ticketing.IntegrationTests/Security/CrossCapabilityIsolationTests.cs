using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Acme.Ticketing.Domain.Notifications;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Acme.Ticketing.IntegrationTests.Live;
using Acme.Ticketing.IntegrationTests.Notifications;

namespace Acme.Ticketing.IntegrationTests.Security;

/// <summary>A host with events, notifications (Mailpit email, recording SMS) and live updates all on, whatever <c>ACME_TEST_MESSAGING</c> says.</summary>
public sealed class CrossCapabilityFactory : ApiFactory
{
    public CrossCapabilityFactory()
        : base(new ApiFactoryOptions
        {
            MessagingMode = MessagingTestMode.Off,
            Settings = NotificationTestSupport.Settings(null, ("Live:Enabled", "true"), ("Live:Backplane:Provider", "None"), ("Live:SendTimeoutMilliseconds", "1000")),
        })
    {
    }
}

/// <summary>
/// T103, SC-1207, FR-1207, FR-1224: five organizers with mixed roles purchase, refund, check in and change events at the same time with the
/// three capabilities on. Nothing reaches a user, an address or a subscriber of another organizer: not an event row, not a notification message
/// (stored or mailed), not a live update; and no live update reaches a role that may not read its kind.
/// </summary>
public sealed class CrossCapabilityIsolationTests(CrossCapabilityFactory factory) : IntegrationTestBase(factory), IClassFixture<CrossCapabilityFactory>
{
    private static readonly string[] Names = ["Alpha", "Bravo", "Charlie", "Delta", "Echo"];

    private static readonly Guid[] Tenants =
    [
        TestData.OrganizerA,
        TestData.OrganizerB,
        Guid.Parse("0193f1d2-0000-7000-8000-0000000000c3"),
        Guid.Parse("0193f1d2-0000-7000-8000-0000000000c4"),
        Guid.Parse("0193f1d2-0000-7000-8000-0000000000c5"),
    ];

    private readonly MailpitClient _mailpit = new(PostgresFixture.Current.MailpitApiUrl);

    public override ValueTask DisposeAsync()
    {
        _mailpit.Dispose();
        return base.DisposeAsync();
    }

    [Fact]
    public async Task Five_organizers_working_at_once_never_reach_each_others_users_addresses_or_subscribers()
    {
        for (var k = 2; k < Tenants.Length; k++)
        {
            await TestData.InsertOrganizerAsync(Factory.ConnectionString, Tenants[k], $"Organizer {Names[k]}");
        }

        var organizers = new List<Org>();
        for (var k = 0; k < Tenants.Length; k++)
        {
            organizers.Add(await ArrangeAsync(k));
        }

        // Live subscribers: administrator, event manager and door staff of every organizer, connected before anything happens.
        var subscribers = new List<(Org Org, string Role, LiveClient Client)>();
        foreach (var org in organizers)
        {
            foreach (var role in new[] { TestTokens.OrganizerAdmin, TestTokens.EventManager, TestTokens.DoorStaff })
            {
                var client = await LiveTestSupport.ConnectAsync(Factory, role, org.Tenant, $"{role}-{org.Name.ToLowerInvariant()}");
                subscribers.Add((org, role, client));
            }
        }

        try
        {
            using var scenario = new NotificationScenario(Factory);
            await Task.WhenAll(organizers.Select(org => RunOrganizerAsync(scenario, org)));

            await Factory.WaitUntilOutboxDrainedAsync();
            var expectedMails = organizers.Sum(o => o.BuyerEmails.Count) + organizers.Count * 4;
            await MessagingTestHelpers.WaitUntilAsync(
                async () =>
                {
                    var rows = await NotificationTestSupport.RowsAsync(Factory);
                    return rows.Count >= expectedMails && rows.All(r => r.Status is "sent" or "skipped" or "failed");
                },
                "every notification message of the five organizers to settle");
            await _mailpit.WaitForAsync(expectedMails, timeout: TimeSpan.FromSeconds(60), cancellationToken: TestContext.Current.CancellationToken);
            // The live-updates consumer works through its queue on its own; a slow host can still be behind when the outbox is drained.
            foreach (var (org, role, client) in subscribers.Where(s => s.Role != TestTokens.DoorStaff))
            {
                await client.WaitForAsync("event-changes", where: m => m.Payload.GetProperty("eventId").GetGuid() == org.EventId);
            }

            foreach (var org in organizers)
            {
                await LiveTestSupport.BarrierAsync(Factory, org.Tenant, [.. subscribers.Where(s => s.Org == org).Select(s => s.Client)]);
            }

            await AssertEventRowsAsync(organizers);
            await AssertNotificationsAsync(organizers);
            await AssertMailAsync(organizers);
            AssertLive(organizers, subscribers);
        }
        finally
        {
            foreach (var (_, _, client) in subscribers)
            {
                await client.DisposeAsync();
            }
        }
    }

    private async Task<Org> ArrangeAsync(int k)
    {
        var tenant = Tenants[k];
        var name = Names[k];
        var domain = $"{name.ToLowerInvariant()}.example";
        await NotificationTestSupport.SaveSettingsAsync(Factory, tenant);
        await NotificationTestSupport.SaveAlertAsync(Factory, tenant, $"alerts-{name.ToLowerInvariant()}", $"alerts@{domain}", AlertKind.OrderPaid, AlertKind.OrderRefunded, AlertKind.EventChanged);
        var eventId = await TestData.InsertEventAsync(
            Factory.ConnectionString, tenant, $"{name} Show", DateTimeOffset.UtcNow.AddHours(-1), endsAt: DateTimeOffset.UtcNow.AddHours(3));
        var typeId = await TestData.InsertTicketTypeAsync(Factory.ConnectionString, eventId, tenant, quantity: 100);
        return new Org(k, tenant, name, domain, eventId, typeId, [$"buyer1@{domain}", $"buyer2@{domain}"]);
    }

    private async Task RunOrganizerAsync(NotificationScenario scenario, Org org)
    {
        var first = scenario.Attendee(1, org.Tenant);
        var second = scenario.Attendee(2, org.Tenant);
        var admin = scenario.Admin(org.Tenant);
        var door = Factory.CreateClient(TestTokens.DoorStaffUser($"door-{org.Name.ToLowerInvariant()}", org.Tenant));

        // Two purchases at once, a refund of one, a check-in of the other, and a change of the event.
        var placed = await Task.WhenAll(
            scenario.PlaceAsync(first, org.EventId, org.TypeId, 2, org.BuyerEmails[0]),
            scenario.PlaceAsync(second, org.EventId, org.TypeId, 1, org.BuyerEmails[1]));
        await Task.WhenAll(scenario.PayAsync(first, placed[0]), scenario.PayAsync(second, placed[1]));
        org.OrderIds.AddRange(placed);

        var codes = await NotificationTestSupport.TicketCodesAsync(Factory, placed[0]);
        var refund = SendAsync(admin, $"/api/v1/orders/{placed[1]}/refund", null);
        var checkIn = SendAsync(door, $"/api/v1/events/{org.EventId}/check-ins", new { ticketCode = codes[0], gate = "North door" });
        var change = ChangeEventAsync(admin, org);
        await Task.WhenAll(refund, checkIn, change);
        (await refund).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await checkIn).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private static async Task ChangeEventAsync(HttpClient admin, Org org)
    {
        var current = JsonNode.Parse(await (await admin.GetAsync($"/api/v1/events/{org.EventId}")).Content.ReadAsStringAsync())!["data"]!;
        var response = await admin.PutAsJsonAsync($"/api/v1/events/{org.EventId}", new
        {
            title = $"{org.Name} Show",
            startsAt = current["startsAt"]!.GetValue<DateTimeOffset>(),
            endsAt = current["endsAt"]!.GetValue<DateTimeOffset>().AddHours(1),
            version = current["version"]!.GetValue<long>(),
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Every outbox row and its consumed records belong to the organizer whose event or order the payload names; nothing is dead.</summary>
    private async Task AssertEventRowsAsync(List<Org> organizers)
    {
        var outbox = await MessagingTestHelpers.OutboxAsync(Factory.ConnectionString);
        outbox.ShouldNotBeEmpty();
        foreach (var org in organizers)
        {
            var identifiers = org.OrderIds.Append(org.EventId).Select(id => id.ToString()).ToList();
            foreach (var other in organizers.Where(o => o != org))
            {
                var foreign = outbox.Where(m => m.TenantId == other.Tenant && identifiers.Exists(id => m.Payload.Contains(id, StringComparison.OrdinalIgnoreCase))).ToList();
                foreign.ShouldBeEmpty($"{other.Name}'s event rows must not name {org.Name}'s orders or event.");
            }

            outbox.Count(m => m.TenantId == org.Tenant).ShouldBeGreaterThan(0);
        }

        var tenantOf = outbox.ToDictionary(m => m.Id, m => m.TenantId);
        var consumed = await MessagingTestHelpers.ConsumedAsync(Factory.ConnectionString);
        consumed.ShouldNotBeEmpty();
        consumed.ShouldAllBe(c => tenantOf.ContainsKey(c.MessageId) && tenantOf[c.MessageId] == c.TenantId);
        (await MessagingTestHelpers.DeadAsync(Factory.ConnectionString)).ShouldBeEmpty();
    }

    /// <summary>Stored messages: tenant, recipient reference and masked recipient all belong to the same organizer.</summary>
    private async Task AssertNotificationsAsync(List<Org> organizers)
    {
        var rows = await NotificationTestSupport.RowsAsync(Factory);
        rows.ShouldNotContain(r => r.Status == "failed");
        foreach (var org in organizers)
        {
            var own = rows.Where(r => r.TenantId == org.Tenant).ToList();
            own.Count(r => r.RecipientKind == "attendee" || r.Kind == "order-paid").ShouldBeGreaterThanOrEqualTo(org.BuyerEmails.Count);
            own.Count(r => r.Kind.StartsWith("alert-", StringComparison.Ordinal)).ShouldBeGreaterThan(0);
            foreach (var row in own)
            {
                if (row.RecipientKind == "user")
                {
                    row.RecipientRef.ShouldBe($"alerts-{org.Name.ToLowerInvariant()}");
                }
                else
                {
                    org.OrderIds.ShouldContain(Guid.Parse(row.RecipientRef), $"{org.Name}'s attendee message names an order of another organizer.");
                }

                row.ToAddress.ShouldBeNull();
            }
        }
    }

    /// <summary>Mailed messages: each goes to one address of the organizer it is about and names no other organizer's event, order or address.</summary>
    private async Task AssertMailAsync(List<Org> organizers)
    {
        var mails = await _mailpit.ListAsync(cancellationToken: TestContext.Current.CancellationToken);
        foreach (var org in organizers)
        {
            var own = mails.Where(m => m.To.All(a => a.EndsWith("@" + org.Domain, StringComparison.OrdinalIgnoreCase))).ToList();
            own.Count.ShouldBeGreaterThanOrEqualTo(org.BuyerEmails.Count + 1, $"{org.Name} should have mail");
        }

        foreach (var mail in mails)
        {
            var org = organizers.Single(o => mail.To.All(a => a.EndsWith("@" + o.Domain, StringComparison.OrdinalIgnoreCase)));
            var read = await _mailpit.ReadAsync(mail.Id, TestContext.Current.CancellationToken);
            var text = read.Subject + "\n" + read.Text + "\n" + read.Html;
            foreach (var other in organizers.Where(o => o != org))
            {
                text.ShouldNotContain($"{other.Name} Show", Case.Sensitive, $"mail to {org.Name} names {other.Name}'s event");
                text.ShouldNotContain(other.Domain, Case.Insensitive, $"mail to {org.Name} names an address of {other.Name}");
                text.ShouldNotContain(other.EventId.ToString(), Case.Insensitive);
                // A mail shows the first eight characters of an order id, which UUID v7 shares between orders made in the same moment:
                // only a prefix that none of this organizer's own orders has can prove a foreign order.
                foreach (var order in other.OrderIds.Where(id => !org.OrderIds.Exists(own => own.ToString()[..8] == id.ToString()[..8])))
                {
                    text.ShouldNotContain(order.ToString()[..8], Case.Insensitive, $"mail to {org.Name} names an order of {other.Name}");
                }
            }
        }
    }

    /// <summary>Live updates: only the own organizer's identifiers, and only the kinds the role may read.</summary>
    private static void AssertLive(List<Org> organizers, List<(Org Org, string Role, LiveClient Client)> subscribers)
    {
        foreach (var (org, role, client) in subscribers)
        {
            // A flush the previous test left pending in the host can reach these subscribers (same tenant ids, an event of that test); an
            // event that is none of this test's five is such a leftover, not a leak. Another organizer's event still fails the checks below.
            var updates = client.Messages
                .Where(m => m.Method is not ("connected" or "resync"))
                .Where(m => organizers.Any(o => o.EventId == m.Payload.GetProperty("eventId").GetGuid()))
                .ToList();
            var allowed = role switch
            {
                TestTokens.DoorStaff => new[] { "availability", "check-ins" },
                _ => ["availability", "orders", "check-ins", "event-changes"],
            };
            updates.ShouldAllBe(m => allowed.Contains(m.Method), $"{role} of {org.Name} received a kind it may not read");

            foreach (var update in updates)
            {
                update.Payload.GetProperty("eventId").GetGuid().ShouldBe(org.EventId, $"{role} of {org.Name} received an update about another organizer's event");
                var raw = update.Payload.GetRawText();
                foreach (var other in organizers.Where(o => o != org))
                {
                    raw.ShouldNotContain(other.EventId.ToString(), Case.Insensitive);
                    raw.ShouldNotContain(other.TypeId.ToString(), Case.Insensitive);
                    other.OrderIds.ShouldAllBe(id => !raw.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));
                }
            }

            // Not vacuous: each role saw what its role table promises.
            updates.ShouldContain(m => m.Method == "availability");
            updates.ShouldContain(m => m.Method == "check-ins");
            if (role != TestTokens.DoorStaff)
            {
                updates.ShouldContain(m => m.Method == "orders");
                updates.ShouldContain(m => m.Method == "event-changes");
            }
        }
    }

    private sealed record Org(int Index, Guid Tenant, string Name, string Domain, Guid EventId, Guid TypeId, IReadOnlyList<string> BuyerEmails)
    {
        public List<Guid> OrderIds { get; } = [];
    }
}
