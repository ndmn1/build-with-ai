using Acme.Ticketing.Application.Identity;
using Acme.Ticketing.Domain.Audit;
using Acme.Ticketing.Infrastructure.Persistence;
using Acme.Ticketing.Infrastructure.Persistence.Interceptors;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Audit;

/// <summary>
/// US4-6, SC-104, FR-116 (research R30): audit records can't be changed or removed, by the storage rules and
/// not only by the absence of an operation, and an organizer that owns records can't be removed.
/// </summary>
public sealed class AuditAppendOnlyTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    public static TheoryData<string> ChangingStatements { get; } =
    [
        "UPDATE audit_records SET actor_id = 'mallory'",
        "UPDATE audit_records SET changes = '[]'::jsonb",
        "DELETE FROM audit_records",
        "TRUNCATE audit_records",
    ];

    [Theory]
    [MemberData(nameof(ChangingStatements))]
    public async Task An_ordinary_session_cannot_change_or_remove_audit_records(string sql)
    {
        await CreateEventAsync();
        var before = await TestData.CountAuditRecordsAsync(Factory.ConnectionString);
        before.ShouldBe(1);

        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var failure = await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync());

        failure.SqlState.ShouldBe("P0001");
        failure.MessageText.ShouldBe("audit records are append-only");
        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(before);
        (await TestData.ReadAuditRecordsAsync(Factory.ConnectionString, (await SingleItemIdAsync())))
            .ShouldHaveSingleItem().ActorId.ShouldBe(DefaultUserId);
    }

    [Fact]
    public async Task An_organizer_that_owns_audit_records_cannot_be_removed()
    {
        // Only audit records, no events: the audit FK alone must hold.
        await CreateEventAsync();
        await using (var removeEvents = new NpgsqlConnection(Factory.ConnectionString))
        {
            await removeEvents.OpenAsync();
            await using var delete = new NpgsqlCommand("DELETE FROM events", removeEvents);
            await delete.ExecuteNonQueryAsync();
        }

        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("DELETE FROM organizers WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", TestData.OrganizerA);
        var failure = await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync());

        failure.SqlState.ShouldBe(PostgresErrorCodes.RestrictViolation);
        failure.ConstraintName.ShouldBe("fk_audit_records_organizers_tenant_id");
    }

    [Theory]
    [InlineData(EntityState.Modified)]
    [InlineData(EntityState.Deleted)]
    public async Task Changing_a_tracked_audit_record_through_the_context_fails_before_any_sql_is_sent(EntityState state)
    {
        await CreateEventAsync();
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Use(TestData.OrganizerA);
        var db = scope.ServiceProvider.GetRequiredService<TicketingDbContext>();
        var record = await db.Set<AuditRecord>().SingleAsync();

        db.Entry(record).State = state;
        var failure = await Should.ThrowAsync<InvalidOperationException>(() => db.SaveChangesAsync());

        failure.Message.ShouldBe(AuditTrailInterceptor.AppendOnlyMessage);
        (await TestData.CountAuditRecordsAsync(Factory.ConnectionString)).ShouldBe(1);
    }

    private async Task<Guid> SingleItemIdAsync()
    {
        await using var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT item_id FROM audit_records", connection);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }
}
