using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Acme.Ticketing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBackgroundJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "job_item_failures",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_failed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_error = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_item_failures", x => x.id);
                    table.CheckConstraint("ck_job_item_failures_consecutive_failures_range", "consecutive_failures >= 1");
                    table.ForeignKey(
                        name: "fk_job_item_failures_organizers_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "organizers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_leases",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    holder_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    lease_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_result = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_leases", x => x.id);
                    table.CheckConstraint("ck_job_leases_consecutive_failures_range", "consecutive_failures >= 0");
                    table.CheckConstraint("ck_job_leases_last_result_values", "last_result IS NULL OR last_result IN ('success', 'failed', 'aborted')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_payments_in_flight",
                table: "payments",
                columns: new[] { "attempted_at", "id" },
                filter: "outcome IN ('pending', 'unknown')");

            migrationBuilder.CreateIndex(
                name: "ix_orders_hold_expires_at_awaiting",
                table: "orders",
                columns: new[] { "hold_expires_at", "id" },
                filter: "status = 'awaiting_payment' AND is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ux_job_item_failures_tenant_id_job_name_item_id",
                table: "job_item_failures",
                columns: new[] { "tenant_id", "job_name", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_job_leases_name",
                table: "job_leases",
                column: "name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "job_item_failures");

            migrationBuilder.DropTable(
                name: "job_leases");

            migrationBuilder.DropIndex(
                name: "ix_payments_in_flight",
                table: "payments");

            migrationBuilder.DropIndex(
                name: "ix_orders_hold_expires_at_awaiting",
                table: "orders");
        }
    }
}
