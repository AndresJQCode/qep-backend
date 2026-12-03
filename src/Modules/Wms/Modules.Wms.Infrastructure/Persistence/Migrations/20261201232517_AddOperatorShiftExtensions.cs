using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOperatorShiftExtensions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "operator_shift_extensions",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operator_shift_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    minutes = table.Column<short>(type: "smallint", nullable: false),
                    previous_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    new_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    device_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operator_shift_extensions", x => x.id);
                    table.CheckConstraint("CK_operator_shift_extensions_minutes", "minutes > 0");
                    table.ForeignKey(
                        name: "FK_operator_shift_extensions_shift",
                        column: x => x.operator_shift_id,
                        principalSchema: "wms",
                        principalTable: "operator_shifts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_operator_shift_extensions_shift",
                schema: "wms",
                table: "operator_shift_extensions",
                columns: new[] { "operator_shift_id", "occurred_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "operator_shift_extensions",
                schema: "wms");
        }
    }
}
