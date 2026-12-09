namespace BuildingBlocks.Application;

/// <summary>
/// Cómo un módulo cuenta y borra lo que guarda de una empresa que se está eliminando (spec 2026-12-08). Vive en BuildingBlocks,
/// como <see cref="IUserReferencePurger"/>, para que Tenancy resuelva <c>IEnumerable&lt;ITenantDataPurger&gt;</c> sin referenciar a
/// ningún módulo de negocio.
/// </summary>
/// <remarks>
/// Cada implementación commitea su propia unidad de trabajo y es idempotente: la eliminación se reintenta entera, así que vuelve
/// a correr sobre lo que ya borró. Un fallo sube: tragarlo dejaría la empresa eliminada con datos adentro.
/// </remarks>
public interface ITenantDataPurger
{
    /// <summary>Nombre del módulo que purga.</summary>
    string Source { get; }

    /// <summary>Todas las columnas que este purgador deja sin filas de la empresa. La prueba de cobertura las compara con el
    /// esquema.</summary>
    IReadOnlyCollection<TenantDataTable> Tables { get; }

    /// <summary>Lo que la vista previa muestra de este módulo; en cero lo que no es suyo.</summary>
    Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Borra y commitea. Devuelve cuántas filas borró: <c>0</c> en un reintento.</summary>
    Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>Una columna que apunta a una empresa.</summary>
public sealed record TenantDataTable(string Schema, string Table, string Column = "tenant_id");

/// <summary>Los conteos de datos de la vista previa. Siempre completos: lo que un módulo no cuenta va en cero.</summary>
public sealed record TenantDataCounts(
    int Invoices, int Orders, int Payments, int PayrollPeriods, int Customers, int Products, int Quotations, int Conversations,
    int Files)
{
    public static TenantDataCounts Zero { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0);

    public TenantDataCounts Add(TenantDataCounts other) => new(
        Invoices + other.Invoices,
        Orders + other.Orders,
        Payments + other.Payments,
        PayrollPeriods + other.PayrollPeriods,
        Customers + other.Customers,
        Products + other.Products,
        Quotations + other.Quotations,
        Conversations + other.Conversations,
        Files + other.Files);
}
