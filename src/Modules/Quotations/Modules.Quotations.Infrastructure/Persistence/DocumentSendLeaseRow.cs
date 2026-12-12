namespace Modules.Quotations.Infrastructure.Persistence;

/// <summary>El lease del envío de un documento (spec 2026-12-11 §2). Una fila de persistencia, no un agregado: la escribe
/// <see cref="DocumentSendLeases"/> con SQL crudo. Sin llaves foráneas, porque apunta a una cotización o a un pedido según
/// <see cref="DocumentKind"/>.</summary>
internal sealed class DocumentSendLeaseRow
{
    public Guid TenantId { get; set; }

    /// <summary>El nombre de <c>SendLeaseDocument</c> (<c>Quotation</c> u <c>Order</c>).</summary>
    public string DocumentKind { get; set; } = string.Empty;

    public Guid DocumentId { get; set; }

    /// <summary>Hasta cuándo es vigente; <c>NULL</c> cuando el envío terminó y soltó el lease.</summary>
    public DateTimeOffset? LeaseUntil { get; set; }
}
