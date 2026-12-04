using System.Diagnostics.Metrics;
using Acme.Ticketing.Application.Jobs;
using Acme.Ticketing.Application.Orders;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;
using static Acme.Ticketing.IntegrationTests.Infrastructure.OrderTestHelpers;

namespace Acme.Ticketing.IntegrationTests.Jobs;

/// <summary>FR-420, FR-421, FR-422, SC-405, constitution VI: logs, metric tags and audit records hold identifiers and counts only (T046).</summary>
public sealed class JobLogScanTests : JobTestBase
{
    private const string BuyerName = "Zyzzyva Secretbuyer";
    private const string BuyerEmail = "zyzzyva.secret@example.invalid";

    private static readonly HashSet<Guid> Poison = [];

    private static readonly string[] Forbidden = [BuyerName, BuyerEmail, "Secretbuyer", "zyzzyva", "tok_sandbox"];

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddScoped<IOrderSettlement>(sp => new PoisoningSettlement(ActivatorUtilities.CreateInstance<OrderSettlement>(sp)));

    private static string Everything(LogEvent e) =>
        e.RenderMessage() + " " + string.Join(' ', e.Properties.Select(p => p.Key + "=" + p.Value)) + " " + e.Exception;

    [Fact]
    public async Task Logs_metric_tags_and_audit_records_of_every_job_hold_no_personal_data_and_one_run_shares_one_correlation_id()
    {
        var (eventId, typeId) = await ArrangeEventAsync(quantity: 1000);
        var poisoned = await InsertOrderWithBuyerAsync(eventId, typeId, "awaiting_payment", 40);
        Poison.Add(poisoned);
        var expiring = await InsertOrderWithBuyerAsync(eventId, typeId, "awaiting_payment", 40);
        var paymentId = Guid.CreateVersion7();
        var unknown = await InsertOrderAsync(
            ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            "awaiting_payment",
            [new LineSpec(typeId, 1)],
            holdExpiresAt: Clock.GetUtcNow().AddMinutes(10),
            payments: [new PaymentSpec(Outcome: "unknown", RequestKey: paymentId.ToString(), AttemptedAt: Clock.GetUtcNow().AddMinutes(-3), Id: paymentId)],
            placedAt: Clock.GetUtcNow().AddMinutes(-5),
            buyerName: BuyerName,
            buyerEmail: BuyerEmail);
        await ChargeAtProviderAsync(paymentId, unknown);
        var tags = new List<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == JobTelemetry.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, t, _) => tags.AddRange(t.ToArray().Select(x => x.Key)));
        listener.SetMeasurementEventCallback<double>((_, _, t, _) => tags.AddRange(t.ToArray().Select(x => x.Key)));
        listener.Start();

        var expiry = CreateJobService(JobsOptions.OrderExpiryName, LoopSettings());
        await expiry.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await WaitUntilAsync(async () => await LeaseAsync(JobsOptions.OrderExpiryName, "last_result") == "success", because: "the expiry run did not finish");
        }
        finally
        {
            await expiry.StopAsync(CancellationToken.None);
        }

        await RunSettlementAsync();
        Provider.LookupsUnavailable = true;
        await RunSettlementAsync();
        await RunPurgeAsync();
        listener.RecordObservableInstruments();

        var events = Factory.Logs.Events;
        events.Where(e => Forbidden.Any(f => Everything(e).Contains(f, StringComparison.OrdinalIgnoreCase)))
            .Select(Everything).ShouldBeEmpty();
        tags.Distinct().ShouldBeSubsetOf(["job", "result", "outcome"]);

        var audits = new List<AuditRow>();
        foreach (var order in new[] { poisoned, expiring, unknown })
        {
            audits.AddRange(await TestData.ReadAuditRecordsAsync(ConnectionString, order));
        }

        audits.ShouldNotBeEmpty();
        audits.Where(a => Forbidden.Any(f => string.Join(' ', a.Changes.Select(c => c.OldValue + " " + c.NewValue)).Contains(f, StringComparison.OrdinalIgnoreCase)))
            .Where(a => a.Action == "order.expired").ShouldBeEmpty();

        var runLines = events.Where(e => e.Properties.ContainsKey("Job") && e.Properties.ContainsKey("CorrelationId")).ToList();
        runLines.ShouldNotBeEmpty();
        runLines.Select(e => e.Properties["CorrelationId"].ToString()).Distinct().Count().ShouldBe(1);
        var correlation = ((ScalarValue)runLines[0].Properties["CorrelationId"]).Value!.ToString();
        var expired = (await TestData.ReadAuditRecordsAsync(ConnectionString, expiring)).Single(a => a.Action == "order.expired");
        expired.CorrelationId.ShouldBe(correlation);

        var completed = events.Single(e => e.RenderMessage().Contains("run completed", StringComparison.Ordinal) && Everything(e).Contains("order-expiry", StringComparison.Ordinal));
        completed.RenderMessage().ShouldContain("found 2");
        completed.RenderMessage().ShouldContain("changed 1");
        completed.RenderMessage().ShouldContain("failed 1");
    }

    private Task<Guid> InsertOrderWithBuyerAsync(Guid eventId, Guid typeId, string status, int placedMinutesAgo) =>
        InsertOrderAsync(
            ConnectionString,
            TestData.OrganizerA,
            eventId,
            "attendee-1",
            status,
            [new LineSpec(typeId, 1)],
            holdExpiresAt: Clock.GetUtcNow().AddMinutes(15 - placedMinutesAgo),
            placedAt: Clock.GetUtcNow().AddMinutes(-placedMinutesAgo),
            buyerName: BuyerName,
            buyerEmail: BuyerEmail);

    private sealed class PoisoningSettlement(IOrderSettlement inner) : IOrderSettlement
    {
        public Task<SettlementResult> ResolvePendingPaymentAsync(Guid orderId, string? attendeeId, CancellationToken cancellationToken) =>
            inner.ResolvePendingPaymentAsync(orderId, attendeeId, cancellationToken);

        public Task<SettlementResult> ExpireAsync(Guid orderId, DateTimeOffset now, CancellationToken cancellationToken) =>
            Poison.Contains(orderId) ? throw new InvalidOperationException("poison") : inner.ExpireAsync(orderId, now, cancellationToken);

        public Task SendReversalAsync(Guid orderId, Guid reversalId, CancellationToken cancellationToken) =>
            inner.SendReversalAsync(orderId, reversalId, cancellationToken);
    }
}
