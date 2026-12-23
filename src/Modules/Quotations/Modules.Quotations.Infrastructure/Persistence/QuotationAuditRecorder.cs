using Modules.Audit.Domain;
using Modules.Quotations.Application;

namespace Modules.Quotations.Infrastructure.Persistence;

// Camino de auditoría atómica (ADR 0019), calcado de PipelineAuditRecorder: la entrada se acumula en QuotationsDbContext y
// commitea o revierte con el cambio. changed_fields va vacío, como en el resto de los módulos con recorder propio.
internal sealed class QuotationAuditRecorder(QuotationsDbContext dbContext) : IQuotationAuditRecorder
{
    private const string Source = "quotations";
    private const string ResourceType = "quotation";
    private const string Outcome = "success";
    private const string NoChangedFields = "[]";

    public void Record(Guid tenantId, Guid actorId, string action, string resourceId, DateTimeOffset occurredAt) =>
        dbContext.AuditEntries.Add(AuditEntry.Create(
            tenantId,
            actorId,
            AuditActorType.Human,
            action,
            ResourceType,
            resourceId,
            Outcome,
            NoChangedFields,
            Source,
            occurredAt));
}
