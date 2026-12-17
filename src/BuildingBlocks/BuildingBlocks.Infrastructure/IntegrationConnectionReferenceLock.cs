namespace BuildingBlocks.Infrastructure;

/// <summary>
/// El <see cref="ReferenceLock"/> de una conexión de Integraciones: serializa su borrado contra quien le escribe una referencia sin FK
/// (la asignación de Facturación electrónica, <c>invoicing.company_providers.connection_id</c>). El orden obligatorio y el nivel de
/// aislamiento están en <see cref="ReferenceLock"/>. La consulta de existencia lee <c>integrations.connections</c> por nombre.
/// </summary>
public static class IntegrationConnectionReferenceLock
{
    public static readonly ReferenceLock Protocol = new(
        "integration connection",
        "integrations.connection-reference",
        (tenantId, connectionId) =>
            $"SELECT EXISTS (SELECT 1 FROM integrations.connections WHERE tenant_id = {tenantId} AND id = {connectionId}) AS \"Value\"");
}
