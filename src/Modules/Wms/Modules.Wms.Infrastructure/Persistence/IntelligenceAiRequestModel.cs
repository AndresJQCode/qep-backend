using Microsoft.EntityFrameworkCore;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// El registro de las llamadas de IA de la bodega (spec 2026-12-07 de la reubicación asistida por IA, §7.1). Mismo criterio que
/// <see cref="RelocationProposalModel"/>: enums como texto y la FK a bodega la crea la migración a mano (el agregado guarda
/// <see cref="Guid"/>). <c>proposal_id</c> no tiene FK: el registro es historia. <c>member_id</c> entra en
/// <see cref="WmsUserReferenceProbe"/>.
/// </summary>
internal static class IntelligenceAiRequestModel
{
    private const int EnumMaxLength = 16;

    public const string WarehouseIndex = "IX_intelligence_ai_requests_warehouse";
    public const string MemberIndex = "IX_intelligence_ai_requests_member";
    public const string WarehouseForeignKey = "FK_intelligence_ai_requests_warehouse";

    public static void Configure(ModelBuilder modelBuilder)
    {
        var request = modelBuilder.Entity<IntelligenceAiRequest>();
        request.ToTable("intelligence_ai_requests", WmsDbContext.Schema, table =>
        {
            table.HasCheckConstraint("CK_intelligence_ai_requests_kind", "kind IN ('Recommendation','Explanation','Question')");
            table.HasCheckConstraint(
                "CK_intelligence_ai_requests_status",
                "status IN ('Pending','Ok','InvalidAnswer','ProviderFailed','RateLimited','Unavailable')");
            table.HasCheckConstraint("CK_intelligence_ai_requests_question", "(kind = 'Question') = (question IS NOT NULL)");
            table.HasCheckConstraint("CK_intelligence_ai_requests_proposal", "(kind = 'Explanation') = (proposal_id IS NOT NULL)");
            table.HasCheckConstraint("CK_intelligence_ai_requests_answer", "(status = 'Ok') = (answer IS NOT NULL)");
            table.HasCheckConstraint("CK_intelligence_ai_requests_completed", "(status = 'Pending') = (completed_at IS NULL)");
        });
        request.HasKey(value => value.Id);
        request.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        request.Property(value => value.TenantId).HasColumnName("tenant_id");
        request.Property(value => value.WarehouseId).HasColumnName("warehouse_id");
        request.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(EnumMaxLength);
        request.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(EnumMaxLength);
        request.Property(value => value.MemberId).HasColumnName("member_id");
        request.Property(value => value.ProposalId).HasColumnName("proposal_id");
        request.Property(value => value.Question).HasColumnName("question").HasMaxLength(IntelligenceAiRequest.QuestionMaxLength);
        request.Property(value => value.Answer).HasColumnName("answer").HasColumnType("jsonb");
        request.Property(value => value.ErrorCode).HasColumnName("error_code").HasMaxLength(64);
        request.Property(value => value.Provider).HasColumnName("provider").HasMaxLength(EnumMaxLength);
        request.Property(value => value.Model).HasColumnName("model").HasMaxLength(64);
        request.Property(value => value.InputTokens).HasColumnName("input_tokens");
        request.Property(value => value.OutputTokens).HasColumnName("output_tokens");
        request.Property(value => value.CreatedAt).HasColumnName("created_at");
        request.Property(value => value.CompletedAt).HasColumnName("completed_at");

        // El registro de una bodega, y las consultas de un miembro para el tope.
        request.HasIndex(value => new { value.TenantId, value.WarehouseId, value.CreatedAt, value.Id }, WarehouseIndex)
            .IsDescending(false, false, true, true);
        request.HasIndex(value => new { value.TenantId, value.MemberId, value.CreatedAt }, MemberIndex)
            .IsDescending(false, false, true);
    }
}
