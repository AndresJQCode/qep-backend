using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Purchases.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPurchasesSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "settings",
                schema: "purchases",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    auto_confirm_on_send = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_settings", x => x.tenant_id);
                    table.CheckConstraint("CK_settings_version", "version >= 1");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "settings",
                schema: "purchases");
        }
    }
}
