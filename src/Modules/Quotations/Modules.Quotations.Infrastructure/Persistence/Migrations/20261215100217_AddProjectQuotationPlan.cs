using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Quotations.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectQuotationPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "project_estimator_id",
                schema: "quotations",
                table: "quotations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_name",
                schema: "quotations",
                table: "quotations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_plan",
                schema: "quotations",
                table: "quotations",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_stage",
                schema: "quotations",
                table: "quotations",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "project_quotation_comments",
                schema: "quotations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quotation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_quotation_comments", x => x.id);
                    table.ForeignKey(
                        name: "FK_project_quotation_comments_quotations_quotation_id",
                        column: x => x.quotation_id,
                        principalSchema: "quotations",
                        principalTable: "quotations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_quotation_comment_files",
                schema: "quotations",
                columns: table => new
                {
                    comment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    file_name = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    mime_type = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_quotation_comment_files", x => new { x.comment_id, x.file_id });
                    table.CheckConstraint("CK_project_quotation_comment_files_position", "position BETWEEN 0 AND 4");
                    table.CheckConstraint("CK_project_quotation_comment_files_size", "size_bytes > 0");
                    table.ForeignKey(
                        name: "FK_project_quotation_comment_files_project_quotation_comments_~",
                        column: x => x.comment_id,
                        principalSchema: "quotations",
                        principalTable: "project_quotation_comments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_quotations_project_stage",
                schema: "quotations",
                table: "quotations",
                sql: "project_stage IN ('Estimating','Pricing','Ready')");

            migrationBuilder.CreateIndex(
                name: "IX_project_quotation_comment_files_file",
                schema: "quotations",
                table: "project_quotation_comment_files",
                column: "file_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_quotation_comments_author",
                schema: "quotations",
                table: "project_quotation_comments",
                column: "author_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_project_quotation_comments_quotation_id",
                schema: "quotations",
                table: "project_quotation_comments",
                column: "quotation_id");

            migrationBuilder.CreateIndex(
                name: "IX_project_quotation_comments_tenant_quotation_created",
                schema: "quotations",
                table: "project_quotation_comments",
                columns: new[] { "tenant_id", "quotation_id", "created_at", "id" },
                descending: new[] { false, false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_quotation_comment_files",
                schema: "quotations");

            migrationBuilder.DropTable(
                name: "project_quotation_comments",
                schema: "quotations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_quotations_project_stage",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_estimator_id",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_name",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_plan",
                schema: "quotations",
                table: "quotations");

            migrationBuilder.DropColumn(
                name: "project_stage",
                schema: "quotations",
                table: "quotations");
        }
    }
}
