namespace Modules.Quotations.Application;

/// <summary>
/// Camino de auditoría atómica de Quotations (tarjeta 604, spec 2026-12-22 D-2): la entrada se acumula en el mismo
/// <c>QuotationsDbContext</c> que el cambio y sale en el mismo <c>SaveChanges</c>, o no sale. No es el <c>IAuditRecorder</c> de
/// Tenancy: ése acumula en <c>TenancyDbContext</c>, que la unidad de trabajo de este módulo no guarda, y la entrada se perdería
/// sin error. Para lo operativo, que se proyecta después, sigue <see cref="IQuotationAuditPublisher"/>.
/// </summary>
public interface IQuotationAuditRecorder
{
    void Record(Guid tenantId, Guid actorId, string action, string resourceId, DateTimeOffset occurredAt);
}
