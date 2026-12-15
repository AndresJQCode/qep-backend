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

    /// <summary>Etapa en que corre (<see cref="TenantDataPurgeStage"/>): el procesador ordena por ella, y dentro de una etapa
    /// respeta el orden de registro. Miembro obligatorio para que cada purgador lo declare a propósito.</summary>
    int Stage { get; }

    /// <summary>Todas las columnas que este purgador deja sin filas de la empresa. La prueba de cobertura las compara con el
    /// esquema.</summary>
    IReadOnlyCollection<TenantDataTable> Tables { get; }

    /// <summary>Lo que la vista previa muestra de este módulo; en cero lo que no es suyo.</summary>
    Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Borra y commitea. Devuelve cuántas filas borró: <c>0</c> en un reintento.</summary>
    Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// Etapas de <see cref="ITenantDataPurger.Stage"/>. Una FK entre esquemas obliga a borrar primero a quien la tiene: el orden de
/// registro en el composition root no puede ser lo que lo garantice, porque lo rompe el próximo que reordene los módulos.
/// </summary>
public static class TenantDataPurgeStage
{
    /// <summary>Casi todos los módulos: nadie de otro esquema los referencia por FK.</summary>
    public const int Default = 0;

    /// <summary>Quien es referenciado por FK desde otros módulos (<c>companies.companies</c>, desde <c>pos.cash_sessions</c>,
    /// <c>support.form_versions</c>, <c>hr.sites</c>, <c>hr.employment_contracts</c>, <c>payroll.company_settings</c>,
    /// <c>payroll.periods</c>, <c>payroll.vacations</c> y <c>payroll.absences</c>): corre cuando ya borraron los que lo
    /// referencian.</summary>
    public const int AfterReferrers = 1;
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
