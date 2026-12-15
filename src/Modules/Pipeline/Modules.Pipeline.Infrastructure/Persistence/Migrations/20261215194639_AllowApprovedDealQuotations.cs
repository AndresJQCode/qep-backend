using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Pipeline.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowApprovedDealQuotations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_deal_quotations_status",
                schema: "pipeline",
                table: "deal_quotations");

            migrationBuilder.AddCheckConstraint(
                name: "CK_deal_quotations_status",
                schema: "pipeline",
                table: "deal_quotations",
                sql: "status IN ('Sent','Converted','Approved')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_deal_quotations_status",
                schema: "pipeline",
                table: "deal_quotations");

            migrationBuilder.AddCheckConstraint(
                name: "CK_deal_quotations_status",
                schema: "pipeline",
                table: "deal_quotations",
                sql: "status IN ('Sent','Converted')");
        }
    }
}
