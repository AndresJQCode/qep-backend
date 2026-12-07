using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modules.Wms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Spec 2026-12-07 (reubicación asistida por IA) §7.6. El <c>Up</c> es sólo expansión: tabla nueva, dos columnas nulables y el
    /// <c>CHECK</c> de origen reemplazado por uno más amplio (no toca filas). El <c>Down</c> falla si ya hay propuestas
    /// <c>AiAssisted</c> y se deshace entero: el rollback de esta rebanada es revertir el código.
    /// </summary>
    public partial class AddIntelligenceAiRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_relocation_proposals_origin",
                schema: "wms",
                table: "relocation_proposals");

            migrationBuilder.AddColumn<string>(
                name: "ai_explanation",
                schema: "wms",
                table: "relocation_proposals",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ai_request_id",
                schema: "wms",
                table: "relocation_proposals",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "intelligence_ai_requests",
                schema: "wms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    question = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    answer = table.Column<string>(type: "jsonb", nullable: true),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    provider = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    model = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    input_tokens = table.Column<long>(type: "bigint", nullable: true),
                    output_tokens = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_intelligence_ai_requests", x => x.id);
                    table.CheckConstraint("CK_intelligence_ai_requests_answer", "(status = 'Ok') = (answer IS NOT NULL)");
                    table.CheckConstraint("CK_intelligence_ai_requests_completed", "(status = 'Pending') = (completed_at IS NULL)");
                    table.CheckConstraint("CK_intelligence_ai_requests_kind", "kind IN ('Recommendation','Explanation','Question')");
                    table.CheckConstraint("CK_intelligence_ai_requests_proposal", "(kind = 'Explanation') = (proposal_id IS NOT NULL)");
                    table.CheckConstraint("CK_intelligence_ai_requests_question", "(kind = 'Question') = (question IS NOT NULL)");
                    table.CheckConstraint("CK_intelligence_ai_requests_status", "status IN ('Pending','Ok','InvalidAnswer','ProviderFailed','RateLimited','Unavailable')");
                });

            // Escrita a mano (el agregado guarda Guid y el snapshot no la conoce), como FK_relocation_proposals_warehouse: si se
            // regenera la migración, hay que reescribirla.
            migrationBuilder.AddForeignKey(
                name: "FK_intelligence_ai_requests_warehouse",
                schema: "wms",
                table: "intelligence_ai_requests",
                column: "warehouse_id",
                principalSchema: "wms",
                principalTable: "warehouses",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddCheckConstraint(
                name: "CK_relocation_proposals_ai",
                schema: "wms",
                table: "relocation_proposals",
                sql: "(origin = 'Rules' AND ai_explanation IS NULL AND ai_request_id IS NULL) OR (origin = 'AiAssisted' AND ai_explanation IS NOT NULL AND ai_request_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_relocation_proposals_origin",
                schema: "wms",
                table: "relocation_proposals",
                sql: "origin IN ('Rules','AiAssisted')");

            migrationBuilder.CreateIndex(
                name: "IX_intelligence_ai_requests_member",
                schema: "wms",
                table: "intelligence_ai_requests",
                columns: new[] { "tenant_id", "member_id", "created_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "IX_intelligence_ai_requests_warehouse",
                schema: "wms",
                table: "intelligence_ai_requests",
                columns: new[] { "tenant_id", "warehouse_id", "created_at", "id" },
                descending: new[] { false, false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_intelligence_ai_requests_warehouse",
                schema: "wms",
                table: "intelligence_ai_requests");

            migrationBuilder.DropTable(
                name: "intelligence_ai_requests",
                schema: "wms");

            migrationBuilder.DropCheckConstraint(
                name: "CK_relocation_proposals_ai",
                schema: "wms",
                table: "relocation_proposals");

            migrationBuilder.DropCheckConstraint(
                name: "CK_relocation_proposals_origin",
                schema: "wms",
                table: "relocation_proposals");

            migrationBuilder.DropColumn(
                name: "ai_explanation",
                schema: "wms",
                table: "relocation_proposals");

            migrationBuilder.DropColumn(
                name: "ai_request_id",
                schema: "wms",
                table: "relocation_proposals");

            migrationBuilder.AddCheckConstraint(
                name: "CK_relocation_proposals_origin",
                schema: "wms",
                table: "relocation_proposals",
                sql: "origin IN ('Rules')");
        }
    }
}
