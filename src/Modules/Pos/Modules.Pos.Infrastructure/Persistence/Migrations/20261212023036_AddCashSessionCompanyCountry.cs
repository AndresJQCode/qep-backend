using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Pos.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-12: <c>pos.cash_sessions.company_country</c>, <c>varchar(2)</c> nullable y sin relleno. Aditiva y sin corte:
    /// un pod viejo abre cajas sin país (null), que venden sin cliente con la regla de Colombia, igual que hoy. Una caja ya
    /// abierta al desplegar queda null hasta cerrarse: una empresa española con caja abierta sigue con el NIT colombiano en las
    /// ventas sin cliente hasta su próximo turno.
    /// </summary>
    public partial class AddCashSessionCompanyCountry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "company_country",
                schema: "pos",
                table: "cash_sessions",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "company_country",
                schema: "pos",
                table: "cash_sessions");
        }
    }
}
