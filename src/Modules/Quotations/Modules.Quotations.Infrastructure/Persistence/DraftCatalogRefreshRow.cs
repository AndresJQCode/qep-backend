namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>La fila de <c>quotations.draft_catalog_refreshes</c> (spec 903 §3.2). Sin FK a la cotización: evitarla ahorra candados
/// cruzados con el guardado del asesor, y una fila sin borrador se descarta al procesarla.</summary>
internal sealed class DraftCatalogRefreshRow
{
    public Guid QuotationId { get; set; }

    public Guid TenantId { get; set; }

    public DateTimeOffset RequestedAt { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public int Attempts { get; set; }
}
