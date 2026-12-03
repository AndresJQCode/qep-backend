using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Companies.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    // Spec 2026-11-28: amplía CK_companies_document_type con los tres documentos de Costa Rica. Es aditiva (expand):
    // la lista nueva es un superconjunto de la vieja, así que ninguna fila existente la incumple y los pods viejos,
    // que sólo escriben los siete códigos de antes, siguen pasando mientras dura el rollout.
    public partial class AddCostaRicaCompanyDocumentTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_companies_document_type",
                schema: "companies",
                table: "companies");

            migrationBuilder.AddCheckConstraint(
                name: "CK_companies_document_type",
                schema: "companies",
                table: "companies",
                sql: "document_type IN ('NIT','CC','CE','PASAPORTE','NIF','NIE','TAX_ID','CED_FIS','DIMEX','CED_JUR')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_companies_document_type",
                schema: "companies",
                table: "companies");

            migrationBuilder.AddCheckConstraint(
                name: "CK_companies_document_type",
                schema: "companies",
                table: "companies",
                sql: "document_type IN ('NIT','CC','CE','PASAPORTE','NIF','NIE','TAX_ID')");
        }
    }
}
