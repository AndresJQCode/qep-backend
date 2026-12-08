namespace BuildingBlocks.Infrastructure;

/// <summary>
/// Candado de Postgres (advisory, de transacción) que serializa el borrado de un proveedor contra quien le escribe una
/// referencia (la orden de compra). Quien escribe la referencia lo toma <see cref="Shared"/>; quien borra el proveedor,
/// <see cref="Exclusive"/>. Gemelo de <see cref="CustomerReferenceLock"/>.
///
/// Devuelve <see cref="FormattableString"/> (BCL) y no depende de EF: cada módulo lo ejecuta con su propio contexto
/// (<c>ExecuteSql</c> / <c>SqlQuery</c>), que lo convierte en parámetros.
///
/// Orden obligatorio: primero el candado y después leer, en sentencias aparte. El escritor corre <see cref="Exists"/>, que lee
/// <c>suppliers.suppliers</c> por nombre, **dentro** de su transacción y ya con el candado compartido: si el borrado ganó la
/// carrera, el escritor espera y al despertar ve la fila borrada. El borrado, ya con el exclusivo, vuelve a mirar las órdenes.
///
/// Esa garantía vale sólo en READ COMMITTED (el nivel por defecto): en REPEATABLE READ o SERIALIZABLE la foto de la
/// transacción se toma en la primera sentencia, antes de esperar el candado, y seguiría viendo la fila borrada.
/// </summary>
public static class SupplierReferenceLock
{
    public static string KeyFor(Guid tenantId, Guid supplierId) =>
        $"suppliers.supplier-reference:{tenantId:N}:{supplierId:N}";

    public static FormattableString Exclusive(Guid tenantId, Guid supplierId)
    {
        var key = KeyFor(tenantId, supplierId);
        return $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))";
    }

    public static FormattableString Shared(Guid tenantId, Guid supplierId)
    {
        var key = KeyFor(tenantId, supplierId);
        return $"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))";
    }

    // Para SqlQuery<bool>: la columna se llama "Value".
    public static FormattableString Exists(Guid tenantId, Guid supplierId) =>
        $"SELECT EXISTS (SELECT 1 FROM suppliers.suppliers WHERE tenant_id = {tenantId} AND id = {supplierId}) AS \"Value\"";
}
