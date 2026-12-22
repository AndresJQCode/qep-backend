namespace BuildingBlocks.Infrastructure;

/// <summary>
/// El <see cref="ReferenceLock"/> de un cliente: serializa su borrado contra quien le escribe una referencia (cotización,
/// pedido, préstamo, contrato de servicio). Quien escribe la referencia lo toma <see cref="Shared"/>; quien borra el cliente,
/// <see cref="Exclusive"/>. El orden obligatorio y el nivel de aislamiento están en <see cref="ReferenceLock"/>.
/// <see cref="Exists"/> lee <c>customers.customers</c> por nombre.
///
/// Las dos instancias comparten el prefijo de clave, así que toman el mismo candado y se excluyen con el borrado y la fusión; sólo
/// cambia la consulta. <see cref="Protocol"/> exige además que el cliente esté activo: la fusión no borra al fusionado, lo deja
/// inactivo, y quien escribe un registro nuevo no puede quedar apuntando a él. <see cref="ExistenceOnly"/> es la excepción de
/// Mensajería, que recibe entrantes de clientes desactivados a mano y no puede perderlos.
/// </summary>
public static class CustomerReferenceLock
{
    private const string KeyPrefix = "customers.customer-reference";

    public static readonly ReferenceLock Protocol = new(
        "customer",
        KeyPrefix,
        (tenantId, customerId) =>
            $"SELECT EXISTS (SELECT 1 FROM customers.customers WHERE tenant_id = {tenantId} AND id = {customerId} AND is_active) AS \"Value\"");

    public static readonly ReferenceLock ExistenceOnly = new(
        "customer",
        KeyPrefix,
        (tenantId, customerId) =>
            $"SELECT EXISTS (SELECT 1 FROM customers.customers WHERE tenant_id = {tenantId} AND id = {customerId}) AS \"Value\"");

    /// <summary>
    /// Para Mensajería: el cliente existe y no está fusionado (<c>merged_into_id IS NULL</c>), esté activo o no. Un desactivado a mano
    /// conserva su conversación; un fusionado no, porque su conversación pasa al que queda (<see cref="MergedInto"/>).
    /// </summary>
    public static readonly ReferenceLock NotMerged = new(
        "customer",
        KeyPrefix,
        (tenantId, customerId) =>
            $"SELECT EXISTS (SELECT 1 FROM customers.customers WHERE tenant_id = {tenantId} AND id = {customerId} AND merged_into_id IS NULL) AS \"Value\"");

    public static string KeyFor(Guid tenantId, Guid customerId) => Protocol.KeyFor(tenantId, customerId);

    public static FormattableString Exclusive(Guid tenantId, Guid customerId) => Protocol.Exclusive(tenantId, customerId);

    public static FormattableString Shared(Guid tenantId, Guid customerId) => Protocol.Shared(tenantId, customerId);

    // Para SqlQuery<Guid?>: la columna se llama "Value". Sin fila no devuelve nada; sin fusión, un NULL.
    public static FormattableString MergedInto(Guid tenantId, Guid customerId) =>
        $"SELECT merged_into_id AS \"Value\" FROM customers.customers WHERE tenant_id = {tenantId} AND id = {customerId}";

    public static FormattableString Exists(Guid tenantId, Guid customerId) => Protocol.Exists(tenantId, customerId);
}
