using System.Security.Cryptography;
using Npgsql;

namespace Acme.Ticketing.IntegrationTests.Infrastructure;

/// <summary>
/// Arranges orders directly in the database (raw SQL past every filter), so each feature 004 story can build the state it
/// needs without the other stories' endpoints: any stored status, hold and grace times, payment attempts and tickets.
/// </summary>
public static class OrderTestHelpers
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>One line: a ticket type, how many admissions and the snapshot price and name.</summary>
    public sealed record LineSpec(Guid? TicketTypeId, int Quantity, decimal UnitPrice = 25.00m, string Name = "General admission");

    /// <summary>One payment attempt row.</summary>
    public sealed record PaymentSpec(
        string Kind = "charge",
        string Outcome = "succeeded",
        string? RequestKey = "pay-key",
        DateTimeOffset? AttemptedAt = null,
        string? ProviderReference = null,
        Guid? ChargePaymentId = null,
        string? DeclineReason = null,
        Guid? Id = null,
        decimal? Amount = null);

    /// <summary>
    /// Inserts one order with its lines and payments, and one ticket per admission when <paramref name="tickets"/> is set
    /// (<c>valid</c>, or <c>void</c> for a refunded order). The hold defaults to placement + 15 minutes (none for a 0 total).
    /// </summary>
    public static async Task<Guid> InsertOrderAsync(
        string connectionString,
        Guid tenantId,
        Guid eventId,
        string attendeeId,
        string status,
        IReadOnlyList<LineSpec> lines,
        DateTimeOffset? holdExpiresAt = null,
        DateTimeOffset? graceEndsAt = null,
        IReadOnlyList<PaymentSpec>? payments = null,
        bool tickets = false,
        string currency = "EUR",
        DateTimeOffset? placedAt = null,
        string buyerName = "Ada Attendee",
        string buyerEmail = "ada@example.com",
        string? requestKey = null,
        Guid? id = null,
        int declinedPaymentCount = 0)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var orderId = id ?? Guid.CreateVersion7();
        var placed = (placedAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var total = lines.Sum(l => l.UnitPrice * l.Quantity);
        DateTimeOffset? hold = total == 0 ? null : (holdExpiresAt ?? placed.AddMinutes(15)).ToUniversalTime();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using (var order = new NpgsqlCommand(
            """
            INSERT INTO orders (id, tenant_id, event_id, attendee_id, buyer_name, buyer_email, buyer_email_normalized, status,
                                currency, total, ticket_count, hold_expires_at, payment_grace_ends_at, declined_payment_count,
                                request_key, placed_at, paid_at, cancelled_at, expired_at, refunded_at, is_deleted,
                                version, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @tenant, @event, @attendee, @name, @email, lower(@email), @status, @currency, @total, @count, @hold,
                    @grace, @declines, @key, @placed,
                    CASE WHEN @status IN ('paid', 'refunded') THEN @placed END,
                    CASE WHEN @status = 'cancelled' THEN @placed END,
                    CASE WHEN @status = 'expired' THEN @hold END,
                    CASE WHEN @status = 'refunded' THEN @placed END,
                    false, 1, @placed, @attendee, @placed, @attendee)
            """,
            connection,
            transaction))
        {
            order.Parameters.AddWithValue("id", orderId);
            order.Parameters.AddWithValue("tenant", tenantId);
            order.Parameters.AddWithValue("event", eventId);
            order.Parameters.AddWithValue("attendee", attendeeId);
            order.Parameters.AddWithValue("name", buyerName);
            order.Parameters.AddWithValue("email", buyerEmail);
            order.Parameters.AddWithValue("status", status);
            order.Parameters.AddWithValue("currency", currency);
            order.Parameters.AddWithValue("total", total);
            order.Parameters.AddWithValue("count", lines.Sum(l => l.Quantity));
            order.Parameters.AddWithValue("hold", (object?)hold ?? DBNull.Value);
            order.Parameters.AddWithValue("grace", (object?)graceEndsAt?.ToUniversalTime() ?? DBNull.Value);
            order.Parameters.AddWithValue("declines", declinedPaymentCount);
            order.Parameters.AddWithValue("key", requestKey ?? $"key-{orderId:N}");
            order.Parameters.AddWithValue("placed", placed);
            await order.ExecuteNonQueryAsync();
        }

        var lineIds = new List<(Guid Id, int Quantity)>();
        foreach (var line in lines)
        {
            var lineId = Guid.CreateVersion7();
            lineIds.Add((lineId, line.Quantity));
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO order_lines (id, tenant_id, order_id, ticket_type_id, ticket_type_name, unit_price, quantity, line_total,
                                         version, created_at, created_by, updated_at, updated_by)
                VALUES (@id, @tenant, @order, @type, @name, @price, @quantity, @price * @quantity, 1, now(), 'seed', now(), 'seed')
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("id", lineId);
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("order", orderId);
            command.Parameters.AddWithValue("type", (object?)line.TicketTypeId ?? DBNull.Value);
            command.Parameters.AddWithValue("name", line.Name);
            command.Parameters.AddWithValue("price", line.UnitPrice);
            command.Parameters.AddWithValue("quantity", line.Quantity);
            await command.ExecuteNonQueryAsync();
        }

        foreach (var payment in payments ?? [])
        {
            var paymentId = payment.Id ?? Guid.CreateVersion7();
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO payments (id, tenant_id, order_id, kind, outcome, amount, currency, provider_reference, provider_key,
                                      request_key, decline_reason, attempted_at, completed_at, charge_payment_id,
                                      version, created_at, created_by, updated_at, updated_by)
                VALUES (@id, @tenant, @order, @kind, @outcome, @amount, @currency, @reference, @id::text, @key, @reason, @attempted,
                        CASE WHEN @outcome IN ('pending', 'unknown') THEN NULL ELSE @attempted END, @charge,
                        1, now(), 'seed', now(), 'seed')
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("id", paymentId);
            command.Parameters.AddWithValue("tenant", tenantId);
            command.Parameters.AddWithValue("order", orderId);
            command.Parameters.AddWithValue("kind", payment.Kind);
            command.Parameters.AddWithValue("outcome", payment.Outcome);
            command.Parameters.AddWithValue("amount", payment.Amount ?? total);
            command.Parameters.AddWithValue("currency", currency);
            command.Parameters.AddWithValue("reference", (object?)payment.ProviderReference ?? DBNull.Value);
            command.Parameters.AddWithValue("key", (object?)payment.RequestKey ?? DBNull.Value);
            command.Parameters.AddWithValue("reason", (object?)payment.DeclineReason ?? DBNull.Value);
            command.Parameters.AddWithValue("attempted", (payment.AttemptedAt ?? placed).ToUniversalTime());
            command.Parameters.AddWithValue("charge", (object?)payment.ChargePaymentId ?? DBNull.Value);
            await command.ExecuteNonQueryAsync();
        }

        if (tickets)
        {
            var ticketStatus = status == "refunded" ? "void" : "valid";
            foreach (var (lineId, quantity) in lineIds)
            {
                for (var n = 0; n < quantity; n++)
                {
                    await using var command = new NpgsqlCommand(
                        """
                        INSERT INTO tickets (id, tenant_id, order_id, event_id, order_line_id, code, status,
                                             version, created_at, created_by, updated_at, updated_by)
                        VALUES (@id, @tenant, @order, @event, @line, @code, @status, 1, now(), 'seed', now(), 'seed')
                        """,
                        connection,
                        transaction);
                    command.Parameters.AddWithValue("id", Guid.CreateVersion7());
                    command.Parameters.AddWithValue("tenant", tenantId);
                    command.Parameters.AddWithValue("order", orderId);
                    command.Parameters.AddWithValue("event", eventId);
                    command.Parameters.AddWithValue("line", lineId);
                    command.Parameters.AddWithValue("code", NewCode());
                    command.Parameters.AddWithValue("status", ticketStatus);
                    await command.ExecuteNonQueryAsync();
                }
            }
        }

        await transaction.CommitAsync();
        return orderId;
    }

    /// <summary>
    /// Sold and held admissions of one ticket type at <paramref name="now"/>, counted with SQL independent of the service:
    /// sold = paid orders; held = awaiting payment with the hold or the grace period still running.
    /// </summary>
    public static async Task<(int Sold, int Held)> ReadTicketCountsAsync(string connectionString, Guid ticketTypeId, DateTimeOffset now)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT coalesce(sum(l.quantity) FILTER (WHERE o.status = 'paid'), 0)::int,
                   coalesce(sum(l.quantity) FILTER (WHERE o.status = 'awaiting_payment'
                       AND (o.hold_expires_at > @now OR o.payment_grace_ends_at > @now)), 0)::int
            FROM order_lines l JOIN orders o ON o.id = l.order_id
            WHERE l.ticket_type_id = @type AND o.is_deleted = false
            """,
            connection);
        command.Parameters.AddWithValue("type", ticketTypeId);
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    /// <summary>Reads one scalar with raw SQL; <c>@id</c> is bound to <paramref name="id"/> when given.</summary>
    public static async Task<T> ScalarAsync<T>(string connectionString, string sql, Guid? id = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        if (id is { } value)
        {
            command.Parameters.AddWithValue("id", value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default! : (T)Convert.ChangeType(result, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Runs one statement with raw SQL; <c>@id</c> is bound to <paramref name="id"/> when given.</summary>
    public static async Task<int> ExecuteAsync(string connectionString, string sql, Guid? id = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        if (id is { } value)
        {
            command.Parameters.AddWithValue("id", value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    private static string NewCode()
    {
        Span<char> chars = stackalloc char[26];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(chars);
    }
}
