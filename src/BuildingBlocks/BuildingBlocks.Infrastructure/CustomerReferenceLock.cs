namespace BuildingBlocks.Infrastructure;

/// <summary>
/// El <see cref="ReferenceLock"/> de un cliente: serializa su borrado contra quien le escribe una referencia (cotización,
/// pedido, préstamo, contrato de servicio). Quien escribe la referencia lo toma <see cref="Shared"/>; quien borra el cliente,
/// <see cref="Exclusive"/>. El orden obligatorio y el nivel de aislamiento están en <see cref="ReferenceLock"/>.
/// <see cref="Exists"/> lee <c>customers.customers</c> por nombre.
/// </summary>
public static class CustomerReferenceLock
{
    public static readonly ReferenceLock Protocol = new(
        "customer",
        "customers.customer-reference",
        (tenantId, customerId) =>
            $"SELECT EXISTS (SELECT 1 FROM customers.customers WHERE tenant_id = {tenantId} AND id = {customerId}) AS \"Value\"");

    public static string KeyFor(Guid tenantId, Guid customerId) => Protocol.KeyFor(tenantId, customerId);

    public static FormattableString Exclusive(Guid tenantId, Guid customerId) => Protocol.Exclusive(tenantId, customerId);

    public static FormattableString Shared(Guid tenantId, Guid customerId) => Protocol.Shared(tenantId, customerId);

    public static FormattableString Exists(Guid tenantId, Guid customerId) => Protocol.Exists(tenantId, customerId);
}
