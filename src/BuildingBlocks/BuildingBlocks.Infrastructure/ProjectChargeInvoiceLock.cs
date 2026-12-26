namespace BuildingBlocks.Infrastructure;

/// <summary>
/// Candado de Postgres (advisory, de transacción) sobre un cobro de proyecto (tarjeta 677): la emisión de su factura electrónica contra
/// anularlo, anular su prefactura o escribirle la factura a mano. Quien escribe la fila <c>Pending</c> lo sostiene hasta su commit; quien anula o escribe a mano lo
/// toma antes de preguntar si hay una factura vigente. Vive aquí porque lo toman dos módulos que no se ven (Projects e Invoicing), como
/// <see cref="InvoicingAssignmentLock"/>. Va antes que el candado de la asignación de la empresa.
///
/// Es otro espacio de claves, el mismo de <see cref="ReferenceLock"/> (<c>hashtextextended(clave, 0)</c> de una sola clave). Exige una
/// transacción abierta: sin ella el candado se suelta al terminar su propia sentencia y no protege nada.
/// </summary>
public static class ProjectChargeInvoiceLock
{
    /// <summary>Prefijo de la clave. Cambiarlo deja de excluir a las réplicas con la versión anterior.</summary>
    public const string KeyPrefix = "invoicing.project-charge";

    public static string KeyFor(Guid tenantId, Guid chargeId) => $"{KeyPrefix}:{tenantId:N}:{chargeId:N}";

    public static FormattableString Exclusive(Guid tenantId, Guid chargeId)
    {
        var key = KeyFor(tenantId, chargeId);
        return $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))";
    }
}
