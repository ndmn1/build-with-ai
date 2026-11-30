using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Acme.Ticketing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrganizersAndAuditTrail : Migration
    {
        private const string PostgreSqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "organizers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_organizers", x => x.id);
                    table.CheckConstraint("ck_organizers_status", "status IN ('Active', 'Suspended')");
                });

            // Register the feature 001 default organizer and every other organizer that already owns events, so
            // the foreign key below keeps every existing event (research R28, SC-109). Safe to re-run.
            if (migrationBuilder.ActiveProvider == PostgreSqlProvider)
            {
                migrationBuilder.Sql(
                    """
                    INSERT INTO organizers (id, name, status, version, created_at, created_by, updated_at, updated_by)
                    VALUES ('0193f1d2-0000-7000-8000-000000000001', 'Default organizer', 'Active', 1, now(), 'migration', now(), 'migration')
                    ON CONFLICT (id) DO NOTHING;

                    INSERT INTO organizers (id, name, status, version, created_at, created_by, updated_at, updated_by)
                    SELECT DISTINCT e.tenant_id, 'Organizer ' || e.tenant_id::text, 'Active', 1, now(), 'migration', now(), 'migration'
                    FROM events e
                    ON CONFLICT (id) DO NOTHING;
                    """);
            }

            migrationBuilder.AddForeignKey(
                name: "fk_events_organizers_tenant_id",
                table: "events",
                column: "tenant_id",
                principalTable: "organizers",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.CreateTable(
                name: "audit_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    actor_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    item_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    changes = table.Column<string>(type: "jsonb", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_audit_records_organizers_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "organizers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_records_tenant_id_actor_id_occurred_at",
                table: "audit_records",
                columns: new[] { "tenant_id", "actor_id", "occurred_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_audit_records_tenant_id_item_type_item_id_occurred_at",
                table: "audit_records",
                columns: new[] { "tenant_id", "item_type", "item_id", "occurred_at" },
                descending: new[] { false, false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_audit_records_tenant_id_occurred_at_id",
                table: "audit_records",
                columns: new[] { "tenant_id", "occurred_at", "id" },
                descending: new[] { false, true, true });

            // Append-only at the database level, for every role including the table owner (research R30,
            // FR-116). Another provider adds its own equivalent when it is implemented (DAT-02).
            if (migrationBuilder.ActiveProvider == PostgreSqlProvider)
            {
                migrationBuilder.Sql(
                    """
                    CREATE FUNCTION audit_records_block_change() RETURNS trigger
                    LANGUAGE plpgsql AS $$
                    BEGIN
                        RAISE EXCEPTION 'audit records are append-only' USING ERRCODE = 'P0001';
                    END;
                    $$;

                    CREATE TRIGGER trg_audit_records_no_update_delete
                        BEFORE UPDATE OR DELETE ON audit_records
                        FOR EACH ROW EXECUTE FUNCTION audit_records_block_change();

                    CREATE TRIGGER trg_audit_records_no_truncate
                        BEFORE TRUNCATE ON audit_records
                        FOR EACH STATEMENT EXECUTE FUNCTION audit_records_block_change();
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == PostgreSqlProvider)
            {
                migrationBuilder.Sql(
                    """
                    DROP TRIGGER IF EXISTS trg_audit_records_no_truncate ON audit_records;
                    DROP TRIGGER IF EXISTS trg_audit_records_no_update_delete ON audit_records;
                    DROP FUNCTION IF EXISTS audit_records_block_change();
                    """);
            }

            migrationBuilder.DropForeignKey(
                name: "fk_events_organizers_tenant_id",
                table: "events");

            migrationBuilder.DropTable(
                name: "audit_records");

            migrationBuilder.DropTable(
                name: "organizers");
        }
    }
}
