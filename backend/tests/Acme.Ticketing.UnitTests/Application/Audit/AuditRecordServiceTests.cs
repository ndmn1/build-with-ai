using Acme.Ticketing.Application.Audit;
using Acme.Ticketing.Domain.Audit;
using NSubstitute;

namespace Acme.Ticketing.UnitTests.Application.Audit;

/// <summary>data-model.md IAuditRecordService / AuditRecordService and AuditRecordResponse (FR-127, API-08).</summary>
public sealed class AuditRecordServiceTests
{
    private static readonly DateTimeOffset OccurredAt = new(2026, 12, 1, 9, 30, 12, TimeSpan.Zero);
    private static readonly CancellationToken Token = new CancellationTokenSource().Token;

    private readonly IAuditRecordReader _reader = Substitute.For<IAuditRecordReader>();

    [Fact]
    public async Task ListAsync_passes_the_query_and_token_to_the_reader()
    {
        var query = new ListAuditRecordsQuery(2, 10, "event", Guid.CreateVersion7(), "ada", "event.updated", OccurredAt.AddDays(-1), OccurredAt);
        _reader.SearchAsync(query, Token).Returns(([], 0));

        await new AuditRecordService(_reader).ListAsync(query, Token);

        await _reader.Received(1).SearchAsync(query, Token);
    }

    [Fact]
    public async Task ListAsync_maps_records_to_responses()
    {
        var itemId = Guid.CreateVersion7();
        var record = AuditRecord.Create("ada", "Ada Lovelace", "event.updated", "event", itemId, OccurredAt, "corr-1",
            [new AuditChange("title", "Old", "New"), new AuditChange("description", "Text", null)]);
        var query = Query();
        _reader.SearchAsync(query, Token).Returns(([record], 1));

        var page = await new AuditRecordService(_reader).ListAsync(query, Token);

        var response = page.Items.ShouldHaveSingleItem();
        response.Id.ShouldBe(record.Id);
        response.OccurredAt.ShouldBe(OccurredAt);
        response.Actor.ShouldBe(new AuditActorResponse("ada", "Ada Lovelace"));
        response.Action.ShouldBe("event.updated");
        response.ItemType.ShouldBe("event");
        response.ItemId.ShouldBe(itemId);
        response.Outcome.ShouldBe("succeeded");
        response.CorrelationId.ShouldBe("corr-1");
        response.Changes.ShouldBe([new AuditChangeResponse("title", "Old", "New"), new AuditChangeResponse("description", "Text", null)]);
    }

    [Fact]
    public async Task A_record_without_a_display_name_maps_to_an_actor_without_a_name()
    {
        var record = AuditRecord.Create("svc", null, "event.created", "event", Guid.CreateVersion7(), OccurredAt, "corr-2", []);
        var query = Query();
        _reader.SearchAsync(query, Token).Returns(([record], 1));

        var response = (await new AuditRecordService(_reader).ListAsync(query, Token)).Items.Single();

        response.Actor.ShouldBe(new AuditActorResponse("svc", null));
        response.Changes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1, 20, 0, 0)]
    [InlineData(1, 20, 20, 1)]
    [InlineData(1, 20, 21, 2)]
    [InlineData(3, 10, 25, 3)]
    public async Task ListAsync_computes_paging_like_events(int pageNumber, int pageSize, int total, int expectedPages)
    {
        var query = Query(pageNumber, pageSize);
        _reader.SearchAsync(query, Token).Returns(([], total));

        var page = await new AuditRecordService(_reader).ListAsync(query, Token);

        page.Page.ShouldBe(pageNumber);
        page.PageSize.ShouldBe(pageSize);
        page.TotalCount.ShouldBe(total);
        page.TotalPages.ShouldBe(expectedPages);
    }

    [Fact]
    public async Task ListAsync_refuses_a_null_query()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => new AuditRecordService(_reader).ListAsync(null!, Token));
    }

    private static ListAuditRecordsQuery Query(int page = 1, int pageSize = 20) =>
        new(page, pageSize, null, null, null, null, null, null);
}
