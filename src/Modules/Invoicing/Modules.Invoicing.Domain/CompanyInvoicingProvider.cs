namespace Modules.Invoicing.Domain;

/// <summary>
/// Spec 2026-12-15 §2: con qué proveedor de facturación y con qué conexión factura una empresa. Una fila por empresa (PK compuesta
/// <c>(tenant_id, company_id)</c>); la empresa es una referencia blanda (otro módulo, sin FK). <b>Toda escritura sube
/// <see cref="Version"/></b>, que es el <c>If-Match</c> del <c>PUT</c> y el token de concurrencia de la fila (como la
/// versión de las demás configuraciones por empresa). Quitar el proveedor no borra la fila: deja los dos campos en <c>null</c> para que la versión siga
/// protegiendo el siguiente <c>If-Match</c>; una versión que volviera a 0 dejaría pasar uno viejo.
/// </summary>
public sealed class CompanyInvoicingProvider
{
    /// <summary>El largo de <see cref="ProviderKey"/> en la base (<c>varchar(40)</c>).</summary>
    public const int ProviderKeyMaxLength = 40;

    private CompanyInvoicingProvider()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid CompanyId { get; private set; }

    /// <summary>Clave del proveedor de facturación (la que declara su adaptador); nula si la empresa no factura.</summary>
    public string? ProviderKey { get; private set; }

    /// <summary>Conexión con la que factura; nula si la empresa no factura. Va junto con <see cref="ProviderKey"/>: o los dos o ninguno
    /// (<c>CK_company_providers_pair</c>).</summary>
    public Guid? ConnectionId { get; private set; }

    /// <summary>Concurrencia optimista y <c>If-Match</c>. Una fila nueva vale 0; cada <see cref="Assign"/> y <see cref="Clear"/> sube uno.
    /// Una empresa sin fila se lee como versión 0.</summary>
    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Si la empresa factura con algún proveedor.</summary>
    public bool Invoices => ProviderKey is not null;

    public static CompanyInvoicingProvider Create(Guid tenantId, Guid companyId, DateTimeOffset now) =>
        new()
        {
            TenantId = tenantId,
            CompanyId = companyId,
            Version = 0,
            CreatedAt = now,
            UpdatedAt = now,
        };

    /// <summary>La empresa factura con la conexión <paramref name="connectionId"/> del proveedor <paramref name="providerKey"/>.</summary>
    public void Assign(string providerKey, Guid connectionId, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(providerKey.Length, ProviderKeyMaxLength);
        ArgumentOutOfRangeException.ThrowIfEqual(connectionId, Guid.Empty);
        ProviderKey = providerKey;
        ConnectionId = connectionId;
        Touch(now);
    }

    /// <summary>La empresa deja de facturar. La fila sigue, con los dos campos en <c>null</c>.</summary>
    public void Clear(DateTimeOffset now)
    {
        ProviderKey = null;
        ConnectionId = null;
        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }
}
