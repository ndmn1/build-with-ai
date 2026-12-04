using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Acme.Ticketing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCheckIns : Migration
    {
        private const string PostgreSqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "check_ins",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ticket_type_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ticket_type_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    checked_in_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    gate = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    staff_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    staff_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_ins", x => x.id);
                    table.CheckConstraint("ck_check_ins_gate_not_blank", "gate IS NULL OR length(btrim(gate)) > 0");
                    table.CheckConstraint("ck_check_ins_staff_id_not_blank", "length(btrim(staff_id)) > 0");
                    table.ForeignKey(
                        name: "fk_check_ins_events_event_id",
                        column: x => x.event_id,
                        principalTable: "events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_check_ins_organizers_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "organizers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_check_ins_ticket_types_ticket_type_id",
                        column: x => x.ticket_type_id,
                        principalTable: "ticket_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_check_ins_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_check_ins_event_id",
                table: "check_ins",
                column: "event_id");

            migrationBuilder.CreateIndex(
                name: "ix_check_ins_tenant_id_event_id_checked_in_at_id",
                table: "check_ins",
                columns: new[] { "tenant_id", "event_id", "checked_in_at", "id" },
                descending: new[] { false, false, true, true });

            migrationBuilder.CreateIndex(
                name: "ix_check_ins_ticket_type_id",
                table: "check_ins",
                column: "ticket_type_id");

            migrationBuilder.CreateIndex(
                name: "ux_check_ins_ticket_id",
                table: "check_ins",
                column: "ticket_id",
                unique: true);

            // Append-only (feature 006 research R92): even a bypass of the application can't change or remove a check-in.
            if (migrationBuilder.ActiveProvider == PostgreSqlProvider)
            {
                migrationBuilder.Sql(
                    """
                    CREATE FUNCTION check_ins_block_change() RETURNS trigger
                    LANGUAGE plpgsql AS $$
                    BEGIN
                        -- The one change allowed is the foreign key's own SET NULL when a ticket type is removed:
                        -- ticket_type_id goes from a value to NULL and nothing else changes (the name stays).
                        IF TG_OP = 'UPDATE'
                           AND OLD.ticket_type_id IS NOT NULL
                           AND NEW.ticket_type_id IS NULL
                           AND (to_jsonb(NEW) - 'ticket_type_id') = (to_jsonb(OLD) - 'ticket_type_id') THEN
                            RETURN NEW;
                        END IF;
                        RAISE EXCEPTION 'check-ins are append-only' USING ERRCODE = 'P0001';
                    END;
                    $$;

                    CREATE TRIGGER check_ins_append_only
                        BEFORE UPDATE OR DELETE ON check_ins
                        FOR EACH ROW EXECUTE FUNCTION check_ins_block_change();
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
                    DROP TRIGGER IF EXISTS check_ins_append_only ON check_ins;
                    DROP FUNCTION IF EXISTS check_ins_block_change();
                    """);
            }

            migrationBuilder.DropTable(
                name: "check_ins");
        }
    }
}
