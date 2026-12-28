using System.Text.Json.Serialization;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>Todo método recibe <c>tenantId</c>: un rol de otro tenant no se alcanza ni por error.</summary>
public interface IProjectRoleRepository
{
    /// <summary>Todos los roles del tenant, archivados incluidos, en el orden guardado (<see cref="ProjectRole.Position"/>).</summary>
    Task<IReadOnlyList<ProjectRole>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(ProjectRole role);
}

/// <summary>Los costos por hora de los roles (spec 2026-12-23, tarjeta 672). Aparte de <see cref="IProjectRoleRepository"/> para que nada que lea
/// roles cargue un costo.</summary>
public interface IProjectRoleCostRepository
{
    /// <summary>Sin seguimiento: todo el historial de la empresa.</summary>
    Task<IReadOnlyList<ProjectRoleCost>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Con seguimiento, el de esa celda (rol, moneda y fecha) o <c>null</c>.</summary>
    Task<ProjectRoleCost?> FindAsync(
        Guid tenantId, Guid roleId, string currency, DateOnly effectiveFrom, CancellationToken cancellationToken);

    void Add(ProjectRoleCost cost);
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

/// <summary>Lo mínimo de un proyecto para leer su plan de cobro: el id, el nombre y la cotización de la que nació (<c>null</c> en un proyecto en blanco).</summary>
public sealed record ProjectBillingRef(Guid Id, string Name, Guid? QuotationId);

/// <summary>Una fila de la lista de proyectos: los conteos los calcula la base, la lista no carga las historias. <c>QuotedScope</c> viene con la
/// fila para calcular el estimado de horas sin una lectura por proyecto (tarjeta 790). Es <c>null</c> en un proyecto sin cotización y en uno cuyo
/// alcance guardado no se puede leer (tarjeta 812).</summary>
public sealed record ProjectListRow(
    Guid Id,
    string Name,
    string CustomerName,
    Guid? QuotationId,
    string? QuotationNumber,
    Guid ResponsibleMemberId,
    ProjectStatus Status,
    int StoriesDone,
    int StoriesTotal,
    int EpicsTotal,
    QuotedScope? QuotedScope,
    DateOnly? ClosedOn,
    string? ClosingNote,
    DateTimeOffset? CancelledAt,
    string? CancelReason);

/// <summary>Todo método recibe <c>tenantId</c>: un proyecto de otro tenant no se alcanza ni por error.</summary>
public interface IProjectRepository
{
    /// <summary>Sin seguimiento, de la más nueva a la más vieja (<c>CreatedAt</c> descendente, después <c>Id</c>). <paramref name="search"/> busca
    /// sin comodines, sin distinguir mayúsculas, por el nombre del proyecto o el del cliente. Las filas y los alcances son dos consultas para
    /// cualquier cantidad de proyectos; si un alcance no se puede leer, se relee proyecto por proyecto y sólo ése queda sin él, registrado. Sólo
    /// salen los que están en alguno de <paramref name="statuses"/>.</summary>
    Task<IReadOnlyList<ProjectListRow>> ListAsync(
        Guid tenantId, IReadOnlyCollection<ProjectStatus> statuses, string? search, CancellationToken cancellationToken);

    /// <summary>Con épicas, historias y los criterios de cada historia (una sola forma del agregado: ninguna instancia tiene historias con
    /// criterios a medio cargar). <c>null</c> si no existe en el tenant.</summary>
    Task<Project?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Una sola consulta (tarjeta 648): el id, el nombre y la cotización de todos los proyectos del tenant, sin cargar historias ni épicas. Sin
    /// seguimiento ni orden.</summary>
    Task<IReadOnlyList<ProjectBillingRef>> ListBillingRefsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>La actividad de una historia, sin seguimiento, de la más nueva a la más vieja (<c>Ordinal</c> descendente).</summary>
    Task<IReadOnlyList<ProjectStoryActivity>> ListActivityAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento (tarjeta 790): lo que el aviso de horas lee del proyecto, sin historias ni épicas. <c>null</c> si no existe en el
    /// tenant, y también si su alcance guardado no se puede leer (tarjeta 812): se registra y las horas se guardan sin aviso.</summary>
    Task<ProjectHoursFacts?> FindHoursFactsAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento, sólo la columna (tarjeta 817): el responsable confirmado en la base, para congelarlo al facturar un cobro. No
    /// sirve <see cref="FindAsync"/>: rastrea el proyecto, y una segunda lectura en la misma petición devuelve la instancia vieja, también si
    /// lo cambiaron mientras respondía el proveedor o se esperaba el candado. <c>null</c> si no existe en el tenant.</summary>
    Task<Guid?> FindResponsibleAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>El id del proyecto de esa cotización en el tenant, o null si no tiene. Sin seguimiento.</summary>
    Task<Guid?> FindIdForQuotationAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);

    Task<IReadOnlySet<Guid>> ListQuotationIdsWithProjectAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(Project project);
}

public interface IProjectsUnitOfWork
{
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Suelta todo lo rastreado sin guardar, para releer lo que otra petición escribió (tarjeta 659).</summary>
    void DiscardPendingChanges();

    /// <summary>Copia de <c>ISuppliersUnitOfWork.BeginTransactionAsync</c>: soltarla sin <c>CommitAsync</c> deshace todo.</summary>
    Task<IProjectsTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>El candado del cobro que también toma Facturación electrónica al emitir (tarjeta 677), hasta el commit. Exige la transacción de
    /// <see cref="BeginTransactionAsync"/>. Lo toman anular el cobro, anular su prefactura y escribirle la factura a mano, antes de leer el gate, y marcar el pago,
    /// antes de preguntar si su factura electrónica está anulada (tarjeta 753).</summary>
    Task LockChargeInvoicingAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken);

    /// <summary>El candado de las horas de un proyecto, hasta el commit (tarjeta 790): quien suma minutos para decidir el aviso lo toma antes de
    /// leer. Exige la transacción de <see cref="BeginTransactionAsync"/>.</summary>
    Task LockHoursAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>El estado guardado del proyecto, reteniendo su fila para compartir hasta el commit (tarjeta 804): quien escribe tiempo lo relee así,
    /// porque no sube la versión. <c>null</c> si no existe en el tenant. Exige la transacción de <see cref="BeginTransactionAsync"/>.</summary>
    Task<ProjectStatus?> HoldStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Retiene la fila del proyecto para cambiar su estado, hasta el commit (tarjeta 804). Exige la transacción de
    /// <see cref="BeginTransactionAsync"/>.</summary>
    Task LockStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);
}

/// <summary>Los cobros con una factura electrónica vigente (tarjeta 677): la que existe o puede existir en el proveedor. El adaptador vive en
/// Bootstrapper (Projects no referencia Invoicing).</summary>
public interface IProjectChargeElectronicInvoices
{
    /// <summary>De esos cobros, los que tienen una; con Facturación electrónica apagada, ninguno.</summary>
    Task<IReadOnlySet<Guid>> ListLiveAsync(Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken);

    /// <summary>Los números de las facturas anuladas de ese cobro (tarjeta 753); ninguno si tiene una vigente, o con Facturación electrónica
    /// apagada, porque nadie podría terminar de soltarlo.</summary>
    Task<IReadOnlySet<string>> ListAnnulledNumbersAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken);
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

    /// <summary>La misma entrada, sin una persona detrás (tarjeta 640): el actor es <c>Guid.Empty</c> de tipo <c>System</c> y el resultado,
    /// siempre <c>success</c>. Calco de <c>ISupportAuditPublisher.PublishSystem</c>.</summary>
    void PublishSystem(
        Guid tenantId,
        string action,
        string resourceType,
        string resourceId,
        IReadOnlyCollection<string> changedFields,
        DateTimeOffset occurredAt);
}

/// <summary>
/// Si una historia tiene tiempo: algún registro (<c>TimeEntry</c>) <b>o</b> un cronómetro corriendo. Con cualquiera de los dos borrar la
/// historia es 422 <c>has_time</c>: de lo contrario el cronómetro quedaría sin historia y el tiempo en curso de esa persona se perdería en
/// silencio. El adaptador es la consulta a las dos tablas del tiempo.
/// </summary>
public interface IProjectStoryTimeProbe
{
    Task<bool> HasTimeAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken);
}

/// <summary>Los filtros de la vista de horas sin cobrar (tarjeta 648), todos opcionales; <c>Through</c> es inclusivo.</summary>
public sealed record UnbilledTimeFilter(Guid? ProjectId, Guid? MemberId, DateOnly? Through);

/// <summary>Un grupo de horas sin cobrar (tarjeta 648): los registros de una persona en un proyecto con los mismos minutos y el mismo valor de
/// <c>billable</c>. Se agrupa por minutos para que quien valora multiplique el valor de <b>un</b> registro, redondeado, por <c>Count</c>: así el
/// total suma valores redondeados por registro sin traer una fila por registro. <c>OldestDate</c> es la fecha más vieja del grupo.</summary>
public sealed record UnbilledTimeGroup(Guid ProjectId, Guid MemberId, bool Billable, int Minutes, int Count, DateOnly OldestDate);

/// <summary>Lo ya cobrado de una historia (tarjeta 651): la suma del <c>value</c> congelado de sus líneas en cobros confirmados, facturados o
/// pagados. No se mueve cuando cambia una tarifa.</summary>
public sealed record BilledStory(Guid StoryId, decimal Value);

/// <summary>El registro facturable sin cobrar más viejo de un filtro, con la historia para su clave <c>HU-n</c> (tarjeta 648).</summary>
public sealed record OldestUnbilledEntry(DateOnly Date, Guid MemberId, Guid ProjectId, Guid StoryId, int StoryNumber);

/// <summary>Todo método recibe <c>tenantId</c>: un registro de otro tenant no se alcanza ni por error.</summary>
public interface ITimeEntryRepository
{
    /// <summary>Con seguimiento. <c>null</c> si no existe en esa historia del tenant (la búsqueda va por tenant, historia e id).</summary>
    Task<TimeEntry?> FindAsync(Guid tenantId, Guid storyId, Guid entryId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento, de la fecha más nueva a la más vieja, después <c>CreatedAt</c> descendente y después <c>Id</c>.</summary>
    Task<IReadOnlyList<TimeEntry>> ListByStoryAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken);

    /// <summary>Una sola consulta agrupada (<c>GROUP BY story_id</c>): los minutos de cada historia del proyecto. Una historia sin registros no
    /// aparece.</summary>
    Task<IReadOnlyDictionary<Guid, int>> SumMinutesByStoryAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Una sola consulta agrupada para todos los proyectos pedidos (tarjeta 790): los minutos de las historias dentro del alcance de
    /// cada uno. Un proyecto sin registros no aparece; sin ids no consulta.</summary>
    Task<IReadOnlyDictionary<Guid, int>> SumInScopeMinutesByProjectAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken);

    /// <summary>Una sola consulta (tarjeta 645): quién registró tiempo en el proyecto, sin repetir a nadie. Un cronómetro corriendo todavía no es un
    /// registro y no cuenta. Es el «quién trabajó» del equipo, no la suma de nadie.</summary>
    Task<IReadOnlyList<Guid>> ListMemberIdsByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Una sola consulta (tarjeta 647): una página de las horas del proyecto con su historia y el estado del cobro que las reclama. El filtro
    /// (fechas inclusivas, persona y estado de cobro) y la página son SQL; el total es el de todo el filtro. Orden: fecha y creación descendentes, después
    /// <c>Id</c>. Sin seguimiento.</summary>
    Task<ProjectTimeEntryPage> ListByProjectAsync(
        Guid tenantId, Guid projectId, ProjectTimeEntryFilter filter, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Con seguimiento, en una sola consulta (tarjeta 647): los registros de ese proyecto con esos ids. Los que no son de ese proyecto y empresa
    /// no vienen; quien llama compara.</summary>
    Task<IReadOnlyList<TimeEntry>> ListByIdsAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken);

    /// <summary>Una sola consulta (tarjeta 647): el estado de cada cobro que reclama un registro, por id. Un id que no existe en el tenant no viene
    /// en el diccionario. El estado de cobro de un registro se deriva de éste (<see cref="TimeEntryBilling"/>); nunca se guarda en el registro.</summary>
    Task<IReadOnlyDictionary<Guid, ProjectChargeStatus>> FindChargeStatusesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken);

    /// <summary>Una sola consulta agrupada (tarjeta 648): las horas de esos proyectos que no se han cobrado, por proyecto, persona, <c>billable</c> y
    /// minutos. Entran los registros no facturables (se cuentan aparte) y los facturables cuyo cobro no está confirmado, facturado ni pagado: sin cobro,
    /// en un borrador o con el cobro anulado. La regla es la de <see cref="TimeEntryBilling"/> escrita en SQL (el tercer sitio de la regla del estado: si
    /// cambia, cambian los tres). Sin seguimiento.</summary>
    Task<IReadOnlyList<UnbilledTimeGroup>> ListUnbilledGroupsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, UnbilledTimeFilter filter, CancellationToken cancellationToken);

    /// <summary>Una sola consulta (tarjeta 648): el registro facturable sin cobrar más viejo del filtro (fecha, creación, id), o <c>null</c> si no hay.</summary>
    Task<OldestUnbilledEntry?> FindOldestUnbilledAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, UnbilledTimeFilter filter, CancellationToken cancellationToken);

    /// <summary>Una sola consulta (tarjeta 648): las personas con alguna hora sin cobrar o no facturable en esos proyectos, sin filtros: son las opciones
    /// del selector de personas, que no deben encogerse al filtrar.</summary>
    Task<IReadOnlyList<Guid>> ListMemberIdsWithUnbilledAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken);

    /// <summary>Con seguimiento (tarjeta 650): las horas facturables del proyecto hasta <paramref name="through"/> (inclusiva) que ningún cobro vivo
    /// reclama. Es el cuarto sitio de la regla del estado (<see cref="TimeEntryBilling"/>). Con <paramref name="outOfScopeOnly"/> (tarjeta 668),
    /// sólo las de historias fuera del alcance.</summary>
    Task<IReadOnlyList<TimeEntry>> ListClaimableAsync(
        Guid tenantId, Guid projectId, DateOnly through, bool outOfScopeOnly, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento (tarjeta 650): los registros que reclama ese cobro.</summary>
    Task<IReadOnlyList<TimeEntry>> ListByChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken);

    /// <summary>Con seguimiento (tarjeta 651): los registros que reclama ese cobro, para sostenerlos o soltarlos.</summary>
    Task<IReadOnlyList<TimeEntry>> ListByChargeForUpdateAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken);

    /// <summary>Una sola consulta sin seguimiento (tarjeta 673): todas las horas del proyecto, facturables o no, cobradas o no, una fila por
    /// registro, con lo que la rentabilidad necesita.</summary>
    Task<IReadOnlyList<CostedHour>> ListCostedAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    void Add(TimeEntry entry);

    void Remove(TimeEntry entry);
}

/// <summary>El cronómetro corriendo de una persona con lo que la pantalla muestra, leído en una sola consulta (cronómetro, proyecto e historia).</summary>
public sealed record RunningTimerRow(
    Guid ProjectId, string ProjectName, Guid StoryId, int StoryNumber, string StoryTitle, DateTimeOffset StartedAt);

/// <summary>Todo método recibe <c>tenantId</c>: un cronómetro de otro tenant no se alcanza ni por error.</summary>
public interface IStoryTimerRepository
{
    /// <summary>Con seguimiento. <c>null</c> si la persona no tiene uno corriendo.</summary>
    Task<StoryTimer?> FindRunningAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento: la proyección de <c>GET /projects/timer</c>.</summary>
    Task<RunningTimerRow?> FindRunningRowAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Con seguimiento: los que corren en el proyecto, de cualquier persona, por hora de inicio e id (tarjeta 804: cerrar los mira y
    /// cancelar los detiene).</summary>
    Task<IReadOnlyList<StoryTimer>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    void Add(StoryTimer timer);

    void Remove(StoryTimer timer);
}

/// <summary>El calendario laboral de la empresa visto desde Proyectos (tarjeta 782). El adaptador vive en Bootstrapper y usa el mismo calendario
/// que los términos de Soporte: Proyectos no referencia Hr ni Support.</summary>
public interface IProjectsWorkCalendar
{
    /// <summary>Los días no laborables entre <paramref name="from"/> y <paramref name="through"/>, ambos inclusive y en orden.</summary>
    Task<IReadOnlyList<DateOnly>> ListNonWorkingDaysAsync(
        Guid tenantId, DateOnly from, DateOnly through, CancellationToken cancellationToken);
}

public sealed record ProjectsMember(Guid MemberId, string Name, string? Email);

/// <summary>Los miembros de la empresa vistos desde Proyectos. El adaptador vive en Bootstrapper: Projects.Application no ve Tenancy por
/// dentro ni Authorization, y quién concede <c>projects.work</c> o <c>projects.manage</c> sale de los roles.</summary>
public interface IProjectsMemberDirectory
{
    /// <summary>Las membresías activas del tenant cuyos roles conceden <c>projects.work</c> o <c>projects.manage</c>, por nombre.</summary>
    Task<IReadOnlyList<ProjectsMember>> ListEligibleAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<bool> IsEligibleAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>El nombre visible (regla de consola: nombre o correo) en cualquier estado; las membresías sin ninguno de los dos no vienen.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);
}

/// <summary>Las horas de un rol en un ítem de la cotización, en el vocabulario de Proyectos. Son horas, no precio.</summary>
public sealed record ProjectsQuotationEstimate(Guid RoleId, decimal Hours);

public sealed record ProjectsQuotationItem(
    Guid Id, string Text, string? Detail, Guid? ServiceTypeId, IReadOnlyList<ProjectsQuotationEstimate> Estimates);

public sealed record ProjectsQuotationPhase(Guid Id, string Name, bool Optional, IReadOnlyList<ProjectsQuotationItem> Items);

public sealed record ProjectsQuotationScope(
    IReadOnlyList<ProjectsQuotationPhase> Phases,
    IReadOnlyList<ProjectsQuotationItem> Items,
    string Assumptions,
    string Exclusions);

/// <summary>
/// Lo que Proyectos lee de una cotización, en su vocabulario y <b>sin ningún campo de precio</b>: ni el de la fase ni el valor del ítem
/// tienen dónde caer. <c>LeadMemberId</c> es el líder (<c>Quotation.AdvisorId</c>). Una estándar o una de noviembre llega con
/// <c>HasProjectPlan = false</c> y <c>Scope = null</c>. <c>AcceptedOptionalPhaseIds</c> son las fases opcionales que el cliente aceptó al
/// aprobar; qué fases son épica lo decide Proyectos (<c>QuotedScope.IncludedPhases</c>), no el adaptador.
/// </summary>
public sealed record ProjectsQuotationFacts(
    Guid Id,
    string Number,
    Guid ClientId,
    string? CustomerName,
    Guid LeadMemberId,
    bool HasProjectPlan,
    bool IsApproved,
    string? Name,
    ProjectsQuotationScope? Scope,
    IReadOnlyList<Guid> AcceptedOptionalPhaseIds);

public sealed record ProjectsApprovedQuotation(Guid Id, string Number, string Name, string? CustomerName);

/// <summary>Las cotizaciones vistas desde Proyectos. Declarado acá y no como referencia a <c>Modules.Quotations.*</c>: ningún módulo de
/// negocio referencia a otro (<c>ProjectsLayerTests</c>) y el adaptador vive en Bootstrapper. No decide nada.</summary>
public interface IProjectsQuotationSource
{
    /// <summary><c>null</c> si no existe en el tenant.</summary>
    Task<ProjectsQuotationFacts?> FindAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);

    /// <summary>Las cotizaciones con plan en <c>Approved</c> del tenant, de la más nueva a la más vieja.</summary>
    Task<IReadOnlyList<ProjectsApprovedQuotation>> ListApprovedAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>Lo que Proyectos lee de un cliente. El adaptador vive en Bootstrapper (Projects.Application no ve Customers) y no decide
/// nada: que un inactivo cuente como no encontrado lo decide el caso de uso. Un fusionado llega inactivo (<c>Customer.ApplyMergedInto</c>).</summary>
public sealed record ProjectsCustomerFacts(
    Guid Id, string Name, bool IsActive, string? IdentificationType, string? IdentificationNumber, string? Email)
{
    /// <summary>El correo al que se le puede escribir: <c>null</c> si la ficha lo tiene vacío o en blanco (tarjeta 659).</summary>
    public string? DeliveryEmail => string.IsNullOrWhiteSpace(Email) ? null : Email;
}

public interface IProjectsCustomerLookup
{
    /// <summary><c>null</c> si no existe en el tenant (uno de otro tenant no se alcanza).</summary>
    Task<ProjectsCustomerFacts?> FindAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken);
}

/// <summary>
/// Los montos congelados de un hito o del soporte, tal como la aprobación de la cotización los guardó (spec 2026-12-22, tarjeta 631): la
/// base antes de IVA, partida en gravada y exenta, y el IVA. Proyectos no calcula nada de esto: lo lee. <paramref name="TaxedBases"/> es la base de
/// cada tasa gravada (tarjeta 731); <c>null</c> en el soporte, en un hito agregado y en una aprobación anterior.
/// </summary>
public sealed record ProjectsBillingAmounts(
    decimal Base, decimal TaxableBase, decimal ExemptBase, decimal TaxAmount, IReadOnlyList<ProjectTaxedBase>? TaxedBases);

/// <summary>Un hito del plan de pagos congelado. <c>Trigger</c> es el disparador, ya traducido al enum de Proyectos (<see cref="ProjectMilestoneTrigger"/>):
/// el adaptador lo traduce por nombre y el JSON lleva el nombre de este enum. <c>Percent</c> es el porcentaje acordado si el hito se acordó en
/// porcentaje y <c>null</c> si se acordó por monto: el adaptador no deriva uno que nadie acordó. En el plan que entrega
/// <see cref="ProjectBillingPlanReader"/>, una fase agregada después que pidió recalcular (tarjeta 670) lo reemplaza, también el nulo.</summary>
public sealed record ProjectsBillingMilestone(
    Guid Id,
    string Name,
    ProjectMilestoneTrigger Trigger,
    Guid? PhaseId,
    DateOnly? Date,
    decimal? Percent,
    ProjectsBillingAmounts Amounts)
{
    /// <summary>Se acordó por monto. Se fija al construirlo desde <c>Percent</c>: el recálculo de la 670 cambia el porcentaje que se muestra,
    /// no cómo se acordó ni de qué mezcla salió (tarjeta 676).</summary>
    public bool AgreedByAmount { get; } = Percent is null;
}

/// <summary>La tarifa por hora de un rol que el líder congeló al cotizar (<c>ProjectPricing.Rates</c>, tarjeta 645). Es la tarifa, no el nombre: el
/// nombre del rol es siempre el actual de la configuración.</summary>
public sealed record ProjectsQuotedRate(Guid RoleId, decimal HourlyRate);

/// <summary>La empresa que factura tal como la cotización la congeló (tarjeta 650): la cuenta (banco y número nulos en una empresa sin cuenta), su
/// país y si cobra IVA. No se vuelve a leer de la empresa: es lo que el cliente aprobó y lo que usan sus hitos.</summary>
public sealed record ProjectsBillingIssuer(
    Guid CompanyId, string? BankName, string? AccountNumber, string AccountCurrency, string? Country, bool ChargesVat);

/// <summary>Lo que Proyectos lee del cobro de una cotización aprobada: la forma de cobro y la moneda, y los hitos y el soporte congelados al
/// aprobar. <c>Issuer</c> (tarjeta 650) es la empresa que factura congelada en la cotización, o <c>null</c> en un proyecto en blanco (sale de los
/// ajustes) o en una cotización sin cuenta de cobro. <c>Support</c> es <c>null</c> sin soporte con precio. <c>AdvanceRequired</c> (tarjeta 638) es si la cotización exige el anticipo:
/// se lee de <c>ProjectPricing</c> y no se copia al proyecto. <c>RoleRates</c> (tarjeta 645) son las tarifas por rol congeladas al cotizar, una
/// por rol para todo el alcance; un proyecto en blanco lleva <c>[]</c>. <c>CutDay</c> (tarjeta 648) es el día de corte de <c>ProjectPricing</c>
/// (1 a 28); <c>null</c> es el último día del mes, y es lo que tiene un proyecto en blanco. Ni <c>AdvanceRequired</c> ni <c>RoleRates</c> ni <c>CutDay</c> ni <c>Issuer</c> llevan
/// valor por defecto: quien arme un plan sin decirlo no compila (un plan sin tarifas sería silenciosamente «todo es de la configuración», y uno sin día de
/// corte, «el último día del mes» sin que nadie lo decidiera). <c>SupportDays</c> (tarjeta 806) son los días de soporte cotizados, de
/// <c>ProjectPricing</c>, y 0 sin soporte; no se deducen de <c>Support</c>, que es el monto. Tampoco lleva valor por defecto: un plan armado sin
/// decirlo sería «no hay soporte» callado.</summary>
public sealed record ProjectsBillingPlan(
    ProjectBillingMode BillingMode,
    string Currency,
    bool AdvanceRequired,
    IReadOnlyList<ProjectsBillingMilestone> Milestones,
    ProjectsBillingAmounts? Support,
    IReadOnlyList<ProjectsQuotedRate> RoleRates,
    int? CutDay,
    ProjectsBillingIssuer? Issuer,
    int SupportDays)
{
    /// <summary>El anticipo: los hitos congelados que se cobran al aprobar la cotización, en el orden del plan. Nunca sale de
    /// <c>ProjectPricing.Milestones</c>.</summary>
    public IReadOnlyList<ProjectsBillingMilestone> AdvanceMilestones =>
        Milestones.Where(milestone => milestone.Trigger == ProjectMilestoneTrigger.Approval).ToList();
}

/// <summary>
/// El plan de cobro de una cotización aprobada visto desde Proyectos. Declarado acá y no como referencia a <c>Modules.Quotations.*</c>:
/// ningún módulo de negocio referencia a otro (<c>ProjectsLayerTests</c>) y el adaptador vive en Bootstrapper. Va aparte de
/// <see cref="IProjectsQuotationSource"/>, que no tiene dónde guardar un precio. <b>No calcula montos</b>: sólo proyecta lo congelado.
/// </summary>
public interface IProjectsBillingPlanSource
{
    /// <summary><c>null</c> si la cotización no existe en el tenant o no tiene precio ni aprobación.</summary>
    Task<ProjectsBillingPlan?> FindAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);

    /// <summary>Los planes de varias cotizaciones en una sola consulta (la lista de proyectos no consulta por fila), con el mismo mapeo que
    /// <see cref="FindAsync"/>. Una cotización que no existe en el tenant, no tiene precio ni aprobación o tiene uno ilegible no viene en el
    /// diccionario; <see cref="FindAsync"/> sí lanza ante un plan ilegible.</summary>
    Task<IReadOnlyDictionary<Guid, ProjectsBillingPlan>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> quotationIds, CancellationToken cancellationToken);

    /// <summary>Lo que valdría el hito de una fase opcional que el cliente no aceptó al aprobar (tarjeta 670), tal como lo calcula la cotización.
    /// <c>null</c> si la cotización no existe en el tenant, no está aprobada, la fase no existe, no es opcional o ya se aceptó.</summary>
    Task<ProjectsBillingAmounts?> FindOptionalPhaseAsync(
        Guid tenantId, Guid quotationId, Guid phaseId, CancellationToken cancellationToken);

    /// <summary>El valor cotizado de cada ítem del plan con su fase (tarjeta 673), tal como está guardado: el adaptador no suma ni elige.
    /// <c>null</c> si la cotización no existe en el tenant o no tiene plan. Va aparte de <see cref="ProjectsBillingPlan"/>: el tablero, la lista y
    /// los procesos leen ese plan y no necesitan los precios de fase.</summary>
    Task<IReadOnlyList<ProjectsQuotedItemValue>?> ListItemValuesAsync(
        Guid tenantId, Guid quotationId, CancellationToken cancellationToken);

    /// <summary>El valor cotizado por fase y tipo de servicio, con la tasa de IVA del documento (tarjeta 676), para repartir la factura de un
    /// hito o del soporte. El adaptador no suma ni elige. <c>null</c> si la cotización no existe en el tenant o no tiene plan y precio.</summary>
    Task<IReadOnlyList<ProjectsQuotedServiceValue>?> ListServiceValuesAsync(
        Guid tenantId, Guid quotationId, CancellationToken cancellationToken);
}

/// <summary>El valor cotizado de un ítem del plan de una cotización; <c>PhaseId</c> nulo es un ítem suelto y <c>Value</c> nulo uno sin precio.</summary>
public sealed record ProjectsQuotedItemValue(Guid? PhaseId, decimal? Value);

/// <summary>Un valor cotizado con la fase de la que sale (<c>null</c> en un ítem suelto y en el soporte), su tipo de servicio, el producto
/// que lo factura y la tasa de IVA del documento.</summary>
public sealed record ProjectsQuotedServiceValue(
    Guid? PhaseId,
    bool InOptionalPhase,
    bool IsSupport,
    Guid ServiceTypeId,
    string Name,
    Guid VariantId,
    bool IsService,
    int TaxPercentage,
    decimal Value);

/// <summary>Un hito de un proyecto con su cobro pagado (tarjeta 638). Los ids de hito salen de la foto de la cotización y nada garantiza que
/// no se repitan entre cotizaciones, así que un pago se identifica por proyecto <b>e</b> hito.</summary>
public sealed record ProjectPaidMilestone(Guid ProjectId, Guid MilestoneId);

/// <summary>Un hito de un proyecto que tiene algún cobro, en cualquier estado (tarjeta 640). Igual que <see cref="ProjectPaidMilestone"/>, se
/// identifica por proyecto <b>e</b> hito.</summary>
public sealed record ProjectTouchedMilestone(Guid ProjectId, Guid MilestoneId);

/// <summary>Todo método recibe <c>tenantId</c>: un cobro de otro tenant no se alcanza ni por error (spec 2026-12-22, tarjeta 633).</summary>
public interface IProjectChargeRepository
{
    /// <summary>Con seguimiento. <c>null</c> si no existe en ese proyecto del tenant (la búsqueda va por tenant, proyecto e id).</summary>
    Task<ProjectCharge?> FindAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento y con sus prefacturas: para leer un cobro que no se va a cambiar. <c>null</c> si no existe en ese proyecto del
    /// tenant.</summary>
    Task<ProjectCharge?> FindUntrackedAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken);

    /// <summary>Con seguimiento y con sus prefacturas: el cobro de una prefactura, al que se llega desde su enlace público (tarjeta 662).</summary>
    Task<ProjectCharge?> FindByPreInvoiceAsync(Guid tenantId, Guid preInvoiceId, CancellationToken cancellationToken);

    /// <summary>Con seguimiento y con sus prefacturas (tarjeta 658): los cobros <c>Confirmed</c> del proyecto con una prefactura <c>Generated</c>
    /// sin cuenta, que es la que se completa al elegirla en los ajustes.</summary>
    Task<IReadOnlyList<ProjectCharge>> ListMissingPreInvoiceAccountAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento, todos los cobros del proyecto, también los anulados, del más nuevo al más viejo (<c>Number</c> descendente).</summary>
    Task<IReadOnlyList<ProjectCharge>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Los mismos, con seguimiento y con sus prefacturas (tarjeta 664): para cambiar su orden de compra.</summary>
    Task<IReadOnlyList<ProjectCharge>> ListByProjectForUpdateAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento. El cobro más reciente (el de <c>Number</c> mayor) de ese hito, también si está anulado; <c>null</c> si nadie lo
    /// ha tocado. Se lee <b>bajo el candado del consecutivo</b>: leerlo antes deja pasar dos clics a la vez.</summary>
    Task<ProjectCharge?> FindLatestOfMilestoneAsync(Guid tenantId, Guid projectId, Guid milestoneId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento. El cobro más reciente del soporte del proyecto, con la misma regla que
    /// <see cref="FindLatestOfMilestoneAsync"/>.</summary>
    Task<ProjectCharge?> FindLatestOfSupportAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento (tarjeta 650). El borrador abierto del proyecto, o <c>null</c>. Se lee <b>bajo el candado del consecutivo</b>.</summary>
    Task<ProjectCharge?> FindOpenDraftAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento, en una sola consulta: los pares proyecto-hito de los cobros de hito <c>Paid</c> de esos proyectos. Un cobro
    /// confirmado, facturado o anulado no es un pago.</summary>
    Task<IReadOnlyList<ProjectPaidMilestone>> ListPaidMilestonesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento, en una sola consulta (tarjeta 640): los pares proyecto-hito de los cobros de hito de esos proyectos en
    /// <b>cualquier</b> estado, también <c>Voided</c>. Es lo que el proceso de los hitos por fecha usa para no volver a marcar lo que alguien ya
    /// marcó o anuló. Un cobro del soporte no tiene hito y no sale. Es lectura para ahorrar trabajo: la defensa contra dos réplicas es leer el
    /// cobro bajo el candado del consecutivo.</summary>
    Task<IReadOnlyList<ProjectTouchedMilestone>> ListTouchedMilestonesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento (tarjeta 802). De esos hitos del proyecto, los que tienen un cobro que no está <c>Voided</c>: con alguno, la
    /// entrega de su fase no se puede revertir.</summary>
    Task<IReadOnlySet<Guid>> ListLiveMilestonesAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento (tarjeta 804). De esos hitos del proyecto, el cobro más reciente (el de <c>Number</c> mayor) de cada uno, en una
    /// sola consulta; un hito sin cobro no viene. Es para mirar, no para escribir: quien cobra lee bajo el candado del consecutivo.</summary>
    Task<IReadOnlyDictionary<Guid, ProjectCharge>> ListLatestOfMilestonesAsync(
        Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento (tarjeta 651): las líneas congeladas de ese cobro.</summary>
    Task<IReadOnlyList<ProjectChargeLine>> ListLinesAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken);

    /// <summary>Una sola consulta agrupada (tarjeta 651): lo cobrado del proyecto por historia, sumando las líneas de sus cobros
    /// confirmados, facturados o pagados.</summary>
    Task<IReadOnlyList<BilledStory>> ListBilledByStoryAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    void Add(ProjectCharge charge);

    void AddLines(IReadOnlyList<ProjectChargeLine> lines);

    /// <summary>Borrar un borrador (tarjeta 651). Quien llama suelta antes sus horas.</summary>
    void Remove(ProjectCharge charge);
}

/// <summary>Las exigencias del anticipo quitadas (spec 2026-12-22, tarjeta 638). Todo método recibe <c>tenantId</c>.</summary>
public interface IProjectAdvanceWaiverRepository
{
    /// <summary>Sin seguimiento. De los proyectos pedidos, los que tienen la exigencia quitada. Una sola consulta para toda la lista.</summary>
    Task<IReadOnlySet<Guid>> ListProjectIdsAsync(Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken);

    void Add(ProjectAdvanceWaiver waiver);
}

/// <summary>El nivel de consumo de horas ya avisado de cada proyecto (tarjeta 790).</summary>
public interface IProjectHoursNoticeRepository
{
    /// <summary>Con seguimiento. <c>null</c> si el proyecto de esa empresa no tiene fila: está en <c>OnTrack</c> y sin avisos.</summary>
    Task<ProjectHoursNotice?> FindAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    void Add(ProjectHoursNotice notice);
}

/// <summary>El evento de un umbral de horas cruzado (tarjeta 790). Sólo agrega el mensaje al outbox: se guarda en la transacción de las
/// horas.</summary>
public interface IProjectHoursEventPublisher
{
    /// <summary><paramref name="consumption"/> es el que cruzó el umbral: siempre trae estimado.</summary>
    void PublishThresholdReached(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid responsibleMemberId,
        HoursConsumption consumption,
        int notice,
        DateTimeOffset occurredAt);
}

/// <summary>Los ajustes de cobro de los proyectos (spec 2026-12-22, tarjeta 645). Todo método recibe <c>tenantId</c>: unos ajustes de otra empresa
/// no se alcanzan ni por error.</summary>
public interface IProjectBillingSettingsRepository
{
    /// <summary>Con seguimiento y con su equipo. <c>null</c> si el proyecto de esa empresa no tiene fila (versión 0, sin equipo).</summary>
    Task<ProjectBillingSettings?> FindAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Una sola consulta (tarjetas 648 y 650): los ajustes de varios proyectos, con su equipo y sin seguimiento. Un proyecto sin fila no
    /// viene en el diccionario.</summary>
    Task<IReadOnlyDictionary<Guid, ProjectBillingSettings>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken);

    void Add(ProjectBillingSettings settings);
}

/// <summary>Una cuenta de cobro de una empresa, tal como la empresa la tiene.</summary>
public sealed record ProjectsCompanyAccount(string BankName, string AccountNumber, string Currency);

/// <summary>Lo que Proyectos lee de una Empresa (tarjeta 650): el nombre, el país, si cobra IVA, si está activa y sus cuentas.</summary>
public sealed record ProjectsCompanyFacts(
    Guid Id, string Name, string Country, bool ChargesVat, bool IsActive, IReadOnlyList<ProjectsCompanyAccount> BankAccounts,
    string DocumentType, string DocumentNumber);

/// <summary>Las empresas vistas desde Proyectos. El adaptador vive en Bootstrapper (Projects no referencia Companies) y no decide nada.</summary>
public interface IProjectsCompanyLookup
{
    /// <summary><c>null</c> si no existe en el tenant.</summary>
    Task<ProjectsCompanyFacts?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
}

public interface IProjectPreInvoiceNumberGenerator
{
    /// <summary>El siguiente número de prefactura de la empresa, en su propia serie (tarjeta 658). Exige la transacción de
    /// <see cref="IProjectsUnitOfWork.BeginTransactionAsync"/>, igual que el del cobro, y quien pide los dos pide primero el del cobro.</summary>
    Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken);
}

public interface IProjectPreInvoiceLinkRepository
{
    /// <summary>El enlace de un envío (tarjeta 659); se guarda con el envío, en el mismo <c>SaveChanges</c>.</summary>
    void Add(ProjectPreInvoiceLink link);

    /// <summary>Sin seguimiento (tarjeta 662): la fila del enlace no cambia nunca. Se busca por el hash, filtrada por el tenant: el de otra
    /// empresa no aparece.</summary>
    Task<ProjectPreInvoiceLink?> FindByTokenHashAsync(Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken);
}

/// <summary>La URL pública del logo de la empresa para la página de la prefactura (tarjeta 662), o <c>null</c> sin logo publicado. El adaptador
/// vive en Bootstrapper (Projects no referencia Storage).</summary>
public interface IProjectsPublicLogo
{
    Task<string?> UrlAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>El consecutivo del cobro, por empresa. Copia de <c>IPurchaseOrderNumberGenerator</c>.</summary>
public interface IProjectChargeNumberGenerator
{
    /// <summary>El siguiente número de la empresa. Exige la transacción de <see cref="IProjectsUnitOfWork.BeginTransactionAsync"/>: el
    /// <c>UPDATE … RETURNING</c> deja bloqueada la fila del contador hasta el commit, y soltar la transacción sin confirmar devuelve el
    /// número.</summary>
    Task<long> NextAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Toma el candado de la fila del contador sin gastar un número (tarjeta 664): las órdenes de compra del cliente y marcar un cobro
    /// van en fila. Crea la fila si falta y la bloquea hasta el commit. Exige la transacción, igual que <see cref="NextAsync"/>.</summary>
    Task LockAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>Las órdenes de compra del cliente (tarjeta 664). Todo método recibe <c>tenantId</c>. Escribirlas exige el candado del consecutivo
/// (<see cref="IProjectChargeNumberGenerator.LockAsync"/>) y leerlas después de tomarlo.</summary>
public interface IClientPurchaseOrderRepository
{
    /// <summary>Sin seguimiento, de la más nueva a la más vieja, también las anuladas.</summary>
    Task<IReadOnlyList<ClientPurchaseOrder>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Lo mismo con seguimiento.</summary>
    Task<IReadOnlyList<ClientPurchaseOrder>> ListByProjectForUpdateAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Sin seguimiento. <c>null</c> si no existe en ese proyecto del tenant.</summary>
    Task<ClientPurchaseOrder?> FindAsync(Guid tenantId, Guid projectId, Guid orderId, CancellationToken cancellationToken);

    /// <summary>De <paramref name="fileIds"/>, los que alguna orden de la empresa nombra, también una anulada.</summary>
    Task<IReadOnlySet<Guid>> FindNamedFilesAsync(Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken);

    void Add(ClientPurchaseOrder order);
}

/// <summary>El logo de la empresa que va en el PDF de la prefactura (tarjeta 660). Los bytes no se serializan en <c>data</c>: viajan como
/// archivo aparte y la plantilla sólo conoce el nombre.</summary>
public sealed record ProjectsPdfLogo(string FileName, [property: JsonIgnore] byte[] Content);

/// <summary>El logo de la empresa para el PDF de la prefactura. El adaptador vive en Bootstrapper (Projects no referencia Storage).</summary>
public interface IProjectsTenantLogo
{
    /// <summary><c>null</c> sin logo, o si no se pudo leer: el PDF sale sin él.</summary>
    Task<ProjectsPdfLogo?> FindAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// <summary>La salida de Proyectos hacia `qcode-pdf`. El adaptador vive en Bootstrapper y pone el destino y el código de falla.</summary>
public interface IProjectsPdfGateway
{
    Task<byte[]> RenderAsync(string source, object data, string fileName, ProjectsPdfLogo? logo, CancellationToken cancellationToken);
}
