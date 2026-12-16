namespace BuildingBlocks.Infrastructure;

/// <summary>
/// Candado de Postgres (advisory, de transacción) que serializa la emisión de una factura contra el cambio de la asignación de
/// facturación de la misma empresa (tarjeta 516). Quien emite lo toma <see cref="Shared"/> antes de leer con qué conexión factura la
/// empresa y lo sostiene hasta el commit de su fila <c>Pending</c>; quien reasigna lo toma <see cref="Exclusive"/>, tras abrir su
/// transacción y antes de guardar, y vuelve a comprobar las facturas abiertas ya con el candado. Vive aquí porque lo toman dos módulos
/// que no se ven (Invoicing y Siigo), como <see cref="CompanyReferenceLock"/>.
///
/// Es otro espacio de claves, el mismo de <see cref="ReferenceLock"/> (<c>hashtextextended(clave, 0)</c> de una sola clave): no entra en
/// el catálogo de dos claves de <c>AdvisoryLockNamespaces</c>. Exige una transacción abierta: sin ella el candado se suelta al terminar
/// su propia sentencia y no protege nada.
/// </summary>
public static class InvoicingAssignmentLock
{
    /// <summary>Prefijo de la clave. Cambiarlo deja de excluir a las réplicas con la versión anterior.</summary>
    public const string KeyPrefix = "invoicing.company-assignment";

    public static string KeyFor(Guid tenantId, Guid companyId) => $"{KeyPrefix}:{tenantId:N}:{companyId:N}";

    public static FormattableString Exclusive(Guid tenantId, Guid companyId)
    {
        var key = KeyFor(tenantId, companyId);
        return $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))";
    }

    public static FormattableString Shared(Guid tenantId, Guid companyId)
    {
        var key = KeyFor(tenantId, companyId);
        return $"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))";
    }
}
