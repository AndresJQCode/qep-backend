using System.Text.Json;
using Modules.Audit.Domain;
using Modules.Invoicing.Application;

namespace Modules.Invoicing.Infrastructure.Persistence;

// Camino de auditoría atómica (ADR 0019), copia del de Loans: la entrada se acumula en InvoicingDbContext y commitea o revierte con la
// asignación, en la misma unidad de trabajo. No pasa por IAuditRecorder, cuya implementación acumula en TenancyDbContext, que
// InvoicingUnitOfWork no guarda: la fila se perdería sin error.
internal sealed class InvoicingAuditPublisher(InvoicingDbContext dbContext) : IInvoicingAuditPublisher
{
    private const string Source = "invoicing";

    public void Publish(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt) =>
        dbContext.AuditEntries.Add(AuditEntry.Create(
            tenantId,
            actorId,
            AuditActorType.Human,
            action,
            resourceType,
            resourceId,
            outcome,
            JsonSerializer.Serialize(changedFields),
            Source,
            occurredAt));

    public void PublishDetails(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string detailsJson,
        DateTimeOffset occurredAt) =>
        dbContext.AuditEntries.Add(AuditEntry.Create(
            tenantId,
            actorId,
            AuditActorType.Human,
            action,
            resourceType,
            resourceId,
            "success",
            detailsJson,
            Source,
            occurredAt));
}
