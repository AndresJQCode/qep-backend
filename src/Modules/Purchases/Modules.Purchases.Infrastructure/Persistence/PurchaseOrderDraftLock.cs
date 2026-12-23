namespace Modules.Purchases.Infrastructure.Persistence;

/// <summary>
/// La clave de dos partes del candado del borrador de una persona para un proveedor (tarjeta 617; los namespaces de dos claves están en
/// <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>). Serializa «buscar el borrador más reciente o crear uno» de
/// <c>draft-lines</c>: sin borrador no hay fila que bloquear, y dos llamadas a la vez crearían dos.
/// </summary>
internal static class PurchaseOrderDraftLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.PurchaseOrderDraft;

    /// <summary>El texto que entra en <c>hashtext</c>: tenant, persona y proveedor como los formatea Postgres.</summary>
    public static string Key(Guid tenantId, Guid memberId, Guid supplierId) => $"{tenantId:D}:{memberId:D}:{supplierId:D}";
}
