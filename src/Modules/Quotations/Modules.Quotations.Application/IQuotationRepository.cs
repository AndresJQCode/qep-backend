using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>Lo que se sabe de una cotización sin cargarla: su tipo y su cliente.</summary>
public sealed record QuotationHeader(QuotationKind Kind, Guid ClientId);

// Todo metodo recibe tenantId primero: el filtro de tenant es parte de la consulta, nunca un
// argumento opcional que el llamador se pueda olvidar. Mismo criterio que ICustomerRepository.
//
// Las fechas de los filtros llegan como instantes: `createdFrom` inclusivo y `createdBefore`
// exclusivo, ya cortados en el día del tenant por quien llama (spec 2026-09-17, punto 3). El
// repositorio no decide husos.
//
// Cotizaciones eliminadas (tarjeta 604, spec §2.5): el borrado es lógico (<c>DeletedAt != null</c>) y todo lector de este puerto las
// excluye, salvo lo que se dice aparte: <see cref="FindByExternalKeyAsync"/> las devuelve; <see cref="CountProjectPlansByRoleAsync"/>
// y <see cref="FindPdfAsync"/> no filtran a propósito (una cotización con plan no se elimina, y el PDF se pide por una cotización
// ya cargada).
public interface IQuotationRepository
{
    /// <summary>El tipo y el cliente de la cotización, sin cargarla: lo que está guardado ahora, aunque ya se haya cargado antes;
    /// <c>null</c> si no existe en el tenant. Lo usan el historial para la guarda de módulo (spec 2026-11-26 §7) y la de
    /// proyecto (spec 2026-12-15 §2), y el guardado para ver si una fusión le cambió el cliente (spec 902).</summary>
    Task<QuotationHeader?> FindHeaderAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken);

    Task<Quotation?> FindAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken);

    /// <summary>Toma el candado de la fila de la cotización hasta que termine la transacción abierta
    /// (<c>IQuotationsUnitOfWork.BeginTransactionAsync</c>, obligatoria): otro que lo pida, o que quiera escribir la fila, espera.
    /// Quien decide sobre lo que va a leer lo toma <b>antes</b> de leerlo (spec 901). Sin fila de ese tenant no hace nada.</summary>
    Task LockAsync(Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken);

    /// <summary>La cotización con plan cuya tarea de estimación es esa (spec 2026-12-15 §2), rastreada y sin líneas ni partes
    /// (el plan no las usa), o <c>null</c>. Sólo ve el tenant pedido.</summary>
    Task<Quotation?> FindByEstimationTaskAsync(
        Guid tenantId, Guid taskId, CancellationToken cancellationToken);

    /// <summary>Los borradores que siguen los datos tributarios de ese cliente (spec 901 §3.2, el mismo filtro que
    /// <c>Quotation.FollowsLiveData</c>), del más viejo al más nuevo. Sólo ve el tenant pedido.</summary>
    Task<IReadOnlyList<QuotationId>> ListDraftIdsFollowingCustomerAsync(
        Guid tenantId, Guid clientId, CancellationToken cancellationToken);

    /// <summary>
    /// Igual que <see cref="FindAsync"/> —con líneas y partes— pero sin rastreo (spec 2026-09-17,
    /// decisión 4): el cálculo previo de «Editar pedido» muta el agregado en memoria, y así nada de
    /// eso puede persistirse aunque algo del mismo scope llame a <c>SaveChangesAsync</c>.
    /// </summary>
    Task<Quotation?> FindUntrackedAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken);

    /// <summary>Una página del listado y el total que la acompaña (US-8), con los filtros
    /// combinables de la propuesta. Cada filtro es opcional y sólo se aplica cuando llega
    /// distinto de null; los que llegan se combinan con AND.
    ///
    /// <c>clientIds</c> es el filtro por NIT: <c>Quotation</c> no guarda el NIT del cliente, así
    /// que <c>ListQuotationsHandler</c> ya lo resolvió a una lista de ids antes de llegar acá
    /// (mismo criterio que <c>cityIds</c> en <c>ICustomerRepository.SearchAsync</c> con el
    /// filtro de Departamento). <c>null</c> es "sin filtro"; una colección vacía es "no matchear
    /// ninguna fila" (el NIT buscado no resolvió a ningún cliente). Independiente de
    /// <c>clientId</c>, que sigue siendo el filtro puntual por combobox.</summary>
    Task<(IReadOnlyList<Quotation> Items, int Total)> SearchAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>Un lote de las cotizaciones que pasan los filtros del listado, en su mismo orden:
    /// lo que lee QuotationsExportProcessor para el Excel. Mismos filtros y misma semántica que
    /// <see cref="SearchAsync"/> —<c>clientIds</c> incluido— porque el archivo tiene que ser lo que
    /// la tabla muestra. Por lotes y no entero: la memoria del worker queda acotada al lote (D8).
    /// El volumen total lo acota el rango obligatorio de a lo sumo un año.
    ///
    /// Keyset y no offset: <paramref name="after"/> es la clave de la última fila del lote
    /// anterior (<c>null</c> en el primero), y el lote es lo que viene después en el orden
    /// <c>(CreatedAt DESC, QuotationNumber DESC)</c>. Una cotización creada o que sale del filtro
    /// durante el export no corre las filas.</summary>
    Task<IReadOnlyList<Quotation>> ListForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        QuotationExportCursor? after,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>Si hay al menos una cotización con esos filtros: el paso 3 de D4, antes de encolar
    /// una exportación. Mismos filtros y misma semántica de <c>clientIds</c> que
    /// <see cref="SearchAsync"/>.</summary>
    Task<bool> AnyForExportAsync(
        Guid tenantId,
        Guid? clientId,
        IReadOnlyCollection<Guid>? clientIds,
        MemberId? advisorId,
        QuotationStatus? status,
        DateTimeOffset? createdFrom,
        DateTimeOffset? createdBefore,
        string? quotationNumber,
        CancellationToken cancellationToken);

    /// <summary>
    /// De los ids dados, cuales tienen al menos una linea. Existe para el listado: su busqueda no
    /// trae las lineas --la tabla no las pinta-- pero la fila si necesita saber si la cotizacion
    /// ya es un documento presentable, y preguntarlo cargando cada agregado seria un SELECT por
    /// fila.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindIdsWithItemsAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// De los ids dados, cuáles requieren envío (spec 2026-11-18 §5): sin líneas o con alguna <c>Physical</c>, la regla
    /// de <see cref="Quotation.RequiresShipping"/>. Para el listado, por el mismo motivo que
    /// <see cref="FindIdsWithItemsAsync"/>.
    /// </summary>
    Task<IReadOnlySet<Guid>> FindIdsRequiringShippingAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken);

    /// <summary>La cotización que creó una integración con esa clave (spec 2026-10-29 §8.3), o la copia que dejó una petición de
    /// duplicar (spec 794), sin rastreo, o <c>null</c>.
    /// Sólo ve el tenant pedido. <b>Devuelve también las eliminadas</b> (<c>DeletedAt != null</c>; spec 604 §2.5): la idempotencia de
    /// la IA tiene que ver la eliminada, o su reintento chocaría con <c>IX_quotations_tenant_external_key</c> y saldría un 500.</summary>
    Task<Quotation?> FindByExternalKeyAsync(
        Guid tenantId, string externalKey, CancellationToken cancellationToken);

    /// <summary>Los instantes en que el miembro creó o copió cotizaciones de proyecto después de <paramref name="since"/>,
    /// del más nuevo al más viejo (spec 814). Las anuladas cuentan: ya gastaron su consecutivo.</summary>
    Task<IReadOnlyList<DateTimeOffset>> ListProjectPlanCreationsSinceAsync(
        Guid tenantId, MemberId createdBy, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>El número de cada cotización, por id, en una sola consulta: lo que la lista de pedidos
    /// muestra como enlace a la cotización de origen (spec 2026-10-15 §6.1).</summary>
    Task<IReadOnlyDictionary<QuotationId, string>> FindNumbersAsync(
        Guid tenantId,
        IReadOnlyCollection<QuotationId> quotationIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// Una página de las cotizaciones con plan (spec 2026-12-15 §2), en el orden de <paramref name="sort"/>, y el total que la
    /// acompaña.
    /// Sólo las que tienen etapa (<c>project_stage IS NOT NULL</c>): las de noviembre no están. <paramref name="search"/> busca en
    /// el número y en el nombre del proyecto, sin comodines, y también encuentra las de los clientes de
    /// <paramref name="searchClientIds"/> (los que coinciden por nombre; <c>null</c> sin búsqueda). Cada filtro es opcional y se combinan con AND. Sin las líneas ni las
    /// partes: la fila no las pinta.
    /// </summary>
    Task<(IReadOnlyList<Quotation> Items, int Total)> SearchProjectPlansAsync(
        Guid tenantId,
        string? search,
        IReadOnlyCollection<Guid>? searchClientIds,
        ProjectQuotationStage? stage,
        QuotationStatus? status,
        MemberId? leadId,
        ProjectQuotationSort sort,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// Cuántas cotizaciones con plan <b>no anuladas</b> usan cada rol en alguna estimación, de una fase o suelta (spec 2026-12-15 §2,
    /// D-17): el diccionario es <c>roleId → cotizaciones</c> y un rol que ninguna usa no aparece. Cuenta cotizaciones y no estimaciones:
    /// un rol en varios ítems de la misma cotización suma uno. Sin filtro de eliminadas, a propósito (spec 604 §2.5): una cotización con plan no
    /// se elimina. Sólo las del tenant. Lo pide Projects por el puerto
    /// <c>IProjectRoleQuotationCounts</c> para la columna «cotizaciones» de su tabla de roles.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> CountProjectPlansByRoleAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Las cotizaciones con plan (<c>project_stage IS NOT NULL</c>) en <c>Approved</c> del tenant, sin rastreo y sin líneas ni partes, de
    /// la más nueva a la más vieja (spec 2026-12-19). Las pide Projects por el puerto <c>IProjectsQuotationSource</c> para el bloque
    /// «cotizaciones sin proyecto» de su lista; como <see cref="CountProjectPlansByRoleAsync"/>, existe para Projects. No pagina: un método
    /// propio es lo correcto, no un bucle de páginas de <see cref="SearchProjectPlansAsync"/> para esquivar <c>MaxPageSize</c>. Una cotización que
    /// no se puede leer (un jsonb que no corresponde a su tipo) se omite y se registra con su id (tarjeta 812): no tumba la lista.
    /// </summary>
    Task<IReadOnlyList<Quotation>> ListApprovedProjectPlansAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(Quotation quotation);

    /// <summary>
    /// Agrega una entrada a la línea de tiempo de la cotización (§2.3 del modelo de datos). Vive
    /// en este repositorio y no en uno propio: siempre se escribe junto con una mutación de
    /// <see cref="Quotation"/>, en la misma unidad de trabajo.
    /// </summary>
    void AddHistoryEntry(QuotationHistoryEntry entry);

    /// <summary>
    /// El PDF ya generado de una cotización, si existe. Vive en este repositorio y no en uno
    /// propio por el mismo motivo que <see cref="AddHistoryEntry"/>: se escribe en la misma
    /// unidad de trabajo que la operación que lo produjo -- exportar o enviar. Sin filtro de eliminadas, a propósito (spec 604 §2.5):
    /// el PDF se pide por una cotización que el llamador ya cargó.
    /// </summary>
    Task<QuotationPdf?> FindPdfAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken);

    void AddPdf(QuotationPdf pdf);

    /// <summary>
    /// La línea de tiempo completa de una cotización, de lo más nuevo a lo más viejo. Sin paginar
    /// a propósito: una cotización acumula decenas de entradas, no miles, y la pantalla las
    /// muestra todas — paginar acá sería complejidad sin caso de uso detrás.
    /// </summary>
    Task<IReadOnlyList<QuotationHistoryEntry>> ListHistoryAsync(
        Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken);
}

/// <summary>
/// Dónde quedó el export (spec 2026-09-12, D8): la fecha de alta y el número de la última fila
/// leída. El número y no el id porque <see cref="QuotationId"/> no se compara, y el número es único
/// por tenant (<c>IX_quotations_tenant_number</c>), así que la clave nunca empata.
/// </summary>
public sealed record QuotationExportCursor(DateTimeOffset CreatedAt, string QuotationNumber);
