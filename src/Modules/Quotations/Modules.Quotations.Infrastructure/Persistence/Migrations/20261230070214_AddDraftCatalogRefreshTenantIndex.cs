using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDraftCatalogRefreshTenantIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_draft_catalog_refreshes_tenant_due",
                schema: "quotations",
                table: "draft_catalog_refreshes",
                columns: new[] { "tenant_id", "next_attempt_at", "quotation_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_draft_catalog_refreshes_tenant_due",
                schema: "quotations",
                table: "draft_catalog_refreshes");
        }
    }
}
