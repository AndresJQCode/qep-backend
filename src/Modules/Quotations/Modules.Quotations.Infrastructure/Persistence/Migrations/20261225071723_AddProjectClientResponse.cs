using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectClientResponse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "project_client_response",
                schema: "quotations",
                table: "quotations",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "details",
                schema: "quotations",
                table: "quotation_history",
                type: "character varying(2100)",
                maxLength: 2100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500,
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "project_client_response",
                schema: "quotations",
                table: "quotations");

            // A mano (spec 792): el AlterColumn generado falla si un texto del cliente ya pasa de 500. Un rollback manual los recorta.
            migrationBuilder.Sql(
                "ALTER TABLE quotations.quotation_history ALTER COLUMN details TYPE character varying(500) "
                + "USING left(details, 500);");
        }
    }
}
