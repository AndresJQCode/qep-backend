namespace Modules.Invoicing.Domain;

/// <summary>
/// Spec 2026-12-15 §2: con qué proveedor de facturación y con qué conexión factura una empresa. Una fila por empresa
/// (PK compuesta <c>(tenant_id, company_id)</c>); la empresa es una referencia blanda (otro módulo, sin FK). Esta primera pieza es
/// sólo el esqueleto del módulo: las operaciones de asignar y quitar, y la versión, llegan con la tarea 2.1.
/// </summary>
public sealed class CompanyInvoicingProvider
{
    private CompanyInvoicingProvider()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; private set; }

    /// <summary>Clave del proveedor de facturación (la que declara su adaptador); nula si la empresa no factura.</summary>
    public string? ProviderKey { get; private set; }

    /// <summary>Conexión con la que factura; nula si la empresa no factura. Va junto con <see cref="ProviderKey"/>.</summary>
    public Guid? ConnectionId { get; private set; }
}
