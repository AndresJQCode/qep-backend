using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Modules.Purchases.Infrastructure.Persistence;

/// <summary>
/// La clave de dos partes del candado de una variante propia en los productos del proveedor (tarjeta 615; los namespaces de dos claves
/// están en <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>). Serializa a quienes deciden el proveedor preferido de la
/// variante: el primer vínculo, cambiar el preferido, quitar un vínculo, guardar el costo confirmado, resolver una revisión (tarjeta 680)
/// y eliminar un proveedor (tarjeta 690). Va antes que las filas de los vínculos y que el candado del proveedor (<c>V → F → P</c>; el
/// borrado del proveedor, <c>V → P → F</c>): en un solo orden no hay abrazos. Público para que Bootstrapper lo tome desde la conexión de
/// Proveedores (<see cref="TakeAsync"/>) sin copiar la clave, como <c>InboundSourceLock</c> de WMS.
/// </summary>
public static class SupplierProductVariantLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.SupplierProductVariant;

    /// <summary>El texto que entra en <c>hashtext</c>: tenant y variante como los formatea Postgres.</summary>
    public static string Key(Guid tenantId, Guid variantId) => $"{tenantId:D}:{variantId:D}";

    /// <summary>
    /// Toma el candado de cada variante hasta el fin de la transacción abierta en <paramref name="database"/>: una por sentencia, sin
    /// repetidas y en orden de id, así dos transacciones que piden las mismas variantes las toman igual y no se abrazan. Fuera de una
    /// transacción el candado se soltaría al terminar la sentencia y no serializaría nada, y por eso lanza.
    /// </summary>
    public static async Task TakeAsync(
        DatabaseFacade database, Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(variantIds);
        if (database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The variant lock requires an open transaction (BeginTransactionAsync).");
        }

        foreach (var variantId in variantIds.Distinct().Order())
        {
            var key = Key(tenantId, variantId);
            await database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Namespace}, hashtext({key}))", cancellationToken);
        }
    }
}
