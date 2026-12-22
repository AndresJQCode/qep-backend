namespace Modules.Purchases.Infrastructure.Persistence;

/// <summary>
/// La clave de dos partes del candado de una variante propia en los productos del proveedor (tarjeta 615; los namespaces de dos claves
/// están en <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>). Serializa a quienes deciden el proveedor preferido de la
/// variante: el primer vínculo, cambiarlo y quitarlo.
/// </summary>
internal static class SupplierProductVariantLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.SupplierProductVariant;

    /// <summary>El texto que entra en <c>hashtext</c>: tenant y variante como los formatea Postgres.</summary>
    public static string Key(Guid tenantId, Guid variantId) => $"{tenantId:D}:{variantId:D}";
}
