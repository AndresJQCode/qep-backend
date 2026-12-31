using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRfidTags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "rfid_tags",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    epc = table.Column<string>(type: "character varying(124)", maxLength: 124, nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_by = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rfid_tags", x => x.id);
                    table.CheckConstraint("CK_rfid_tags_epc", "epc ~ '^([0-9A-F]{4}){1,31}$'");
                });

            migrationBuilder.CreateIndex(
                name: "IX_rfid_tags_tenant_epc",
                schema: "wms",
                table: "rfid_tags",
                columns: new[] { "tenant_id", "epc" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rfid_tags",
                schema: "wms");
        }
    }
}
