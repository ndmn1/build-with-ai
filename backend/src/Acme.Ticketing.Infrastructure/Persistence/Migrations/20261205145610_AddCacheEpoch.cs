using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Acme.Ticketing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCacheEpoch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cache_epoch",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    epoch = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cache_epoch", x => x.id);
                    table.CheckConstraint("ck_cache_epoch_single_row", "id = 1");
                });

            migrationBuilder.InsertData(
                table: "cache_epoch",
                columns: new[] { "id", "epoch" },
                values: new object[] { (short)1, 0L });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cache_epoch");
        }
    }
}
