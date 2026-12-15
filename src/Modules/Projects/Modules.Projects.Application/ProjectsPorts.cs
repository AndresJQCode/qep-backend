using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Todo método recibe <c>tenantId</c>: un rol de otro tenant no se alcanza ni por error.</summary>
public interface IProjectRoleRepository
{
    /// <summary>Todos los roles del tenant, archivados incluidos, en el orden guardado (<see cref="ProjectRole.Position"/>).</summary>
    Task<IReadOnlyList<ProjectRole>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(ProjectRole role);
}

/// <summary>
/// Cuántas cotizaciones con plan usan cada rol (spec 2026-12-15 §2, D-17): la columna «cotizaciones» de la tabla de roles. Declarado acá y
/// no como referencia a <c>Modules.Quotations.*</c>: ningún módulo de negocio referencia a otro (<c>ProjectsLayerTests</c>), y el
/// adaptador vive en Bootstrapper. Cuenta las cotizaciones no anuladas con alguna estimación del rol; un rol que ninguna usa no aparece
/// en el diccionario (el llamador lo toma como 0).
/// </summary>
public interface IProjectRoleQuotationCounts
{
    Task<IReadOnlyDictionary<Guid, int>> CountAsync(Guid tenantId, CancellationToken cancellationToken);
}

public interface IProjectsUnitOfWork
{
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Copia de <c>ISuppliersUnitOfWork.BeginTransactionAsync</c>: soltarla sin <c>CommitAsync</c> deshace todo.</summary>
    Task<IProjectsTransaction> BeginTransactionAsync(CancellationToken cancellationToken);
}

public interface IProjectsTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

public interface IServiceTypeRepository
{
    /// <summary>Todos los tipos del tenant, archivados incluidos. Sin orden garantizado: la presentación ordena.</summary>
    Task<IReadOnlyList<ServiceType>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<ServiceType?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    Task<ServiceType?> FindDefaultAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(ServiceType type);
}

public interface IScopeTemplateRepository
{
    /// <summary>Todas las plantillas del tenant para la lista, sin seguimiento. Sin orden garantizado: la presentación ordena.</summary>
    Task<IReadOnlyList<ScopeTemplate>> ListSummariesAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<ScopeTemplate?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    void Add(ScopeTemplate scopeTemplate);

    void Remove(ScopeTemplate scopeTemplate);
}

/// <summary>
/// Lo que Proyectos lee de una variante del catálogo, en el vocabulario de Proyectos. El adaptador vive en Bootstrapper: Projects.Application
/// no ve Catalog. <c>IsActive</c> es variante <b>y</b> producto activos; <c>TaxPercentage</c> y <c>TaxKind</c> son el porcentaje de IVA y el
/// tipo de la tasa del producto, <c>null</c> sin tasa o con una que ya no existe.
/// </summary>
public sealed record ProjectsVariantFacts(
    Guid VariantId,
    Guid ProductId,
    string Name,
    string Code,
    bool IsActive,
    bool IsService,
    int? TaxPercentage,
    string? TaxKind);

public interface IProjectsCatalogLookup
{
    /// <summary>Una consulta por lote. Un id que no existe o es de otro tenant no aparece.</summary>
    Task<IReadOnlyDictionary<Guid, ProjectsVariantFacts>> FindVariantsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}

public interface IProjectsSiigoCodes
{
    /// <summary>El código de producto de Siigo de cada variante vinculada; con varias conexiones gana el vínculo más reciente.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
}

// Auditoría operativa como puerto propio del módulo (mismo contrato que ILoansAuditPublisher): el adaptador acumula la entrada en el
// contexto del módulo para que commitee o revierta con el cambio de negocio.
public interface IProjectsAuditPublisher
{
    void Publish(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string outcome,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt);
}
