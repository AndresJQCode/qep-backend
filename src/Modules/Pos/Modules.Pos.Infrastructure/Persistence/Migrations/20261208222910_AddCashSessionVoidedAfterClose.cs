using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Pos.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-08: lo anulado después del cierre, cinco columnas <c>NOT NULL DEFAULT 0</c> en
    /// <c>pos.cash_sessions</c>. Aditiva y sin corte: un pod viejo inserta con el default y sigue rechazando la
    /// anulación de una caja cerrada. Sin relleno: 0 es el valor correcto de toda caja existente, porque hasta hoy
    /// ninguna anulación después del cierre fue posible.
    /// </summary>
    public partial class AddCashSessionVoidedAfterClose : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "voided_after_close_card_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "voided_after_close_cash_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "voided_after_close_count",
                schema: "pos",
                table: "cash_sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "voided_after_close_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "voided_after_close_transfer_total",
                schema: "pos",
                table: "cash_sessions",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "voided_after_close_card_total",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "voided_after_close_cash_total",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "voided_after_close_count",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "voided_after_close_total",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "voided_after_close_transfer_total",
                schema: "pos",
                table: "cash_sessions");
        }
    }
}
