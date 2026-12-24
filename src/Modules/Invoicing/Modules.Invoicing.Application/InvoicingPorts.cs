using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

// Spec 2026-12-15 §2: los puertos de Invoicing. Invoicing no ve a ningún proveedor de facturación ni a Companies: proveedores,
// conexiones, pasos, facturas abiertas y empresas entran por estos puertos, y sus adaptadores viven en src/Bootstrapper
// (InvoicingLayerTests). Invoicing nunca pregunta por un proveedor concreto.

/// <summary>Una conexión de un proveedor de facturación del tenant: el nombre que le puso quien la creó.</summary>
public sealed record InvoicingConnectionRef(Guid Id, string Name);

/// <summary>Una factura que todavía no terminó de salir. <paramref name="Status"/> es <c>"Sending"</c> (saliendo) o <c>"ToConfirm"</c> (no
/// se sabe si salió); <paramref name="OrderNumber"/> es el que muestra <c>/orders</c>, nulo si el pedido ya no está. La de un Cobro de
/// proyecto no tiene pedido: <paramref name="OrderId"/> y <paramref name="OrderNumber"/> van los dos en nulo.
/// <para>
/// Los tres últimos existen para que la pantalla enlace la factura de un cobro
/// (<c>/projects/{projectId}/charges/{projectChargeId}/electronic-invoice</c>) y diga a quién pedirle que la resuelva; en la de un
/// pedido van en nulo. <paramref name="ProjectChargeId"/> va siempre en la de un cobro;
/// <paramref name="ProjectId"/> y <paramref name="ProjectName"/> van en nulo si el cobro no se encuentra en la empresa. Se dan sin exigir
/// permisos de Proyectos, igual que el número del pedido: la factura frena el cambio de todas formas.
/// </para></summary>
public sealed record InvoicingOpenInvoice(
    Guid? OrderId,
    string? OrderNumber,
    InvoicingOpenInvoiceStatus Status,
    Guid? ProjectId = null,
    Guid? ProjectChargeId = null,
    string? ProjectName = null);

/// <summary>
/// Lo que el proveedor tiene que reflejar de un cambio de asignación: las conexiones <b>suyas</b> que se sueltan y que se asignan a la
/// empresa. Cada proveedor recibe sólo las suyas (<see cref="AssignmentWriter"/> las reparte por la clave de cada uno).
/// <paramref name="ActorId"/> es quien lo pidió: el proveedor lo deja en su propia auditoría y no lo lee de la petición, porque corre en
/// otro ámbito de servicios.
/// <para>
/// <paramref name="ExpectedConnectionVersion"/> es opaca para Invoicing: la versión que quien llama vio de la configuración que el
/// proveedor tiene para la conexión que nombró, la asignada (<paramref name="AssignedConnectionId"/>) o, si el cambio sólo suelta, la
/// soltada (<paramref name="ReleasedConnectionId"/>). Invoicing sólo la reenvía, en el primer cambio de la operación que toca esa
/// conexión, y el proveedor la compara contra lo que relee dentro de la transacción. <c>null</c> cuando quien llama no la tiene (el
/// <c>PUT</c> nuevo) o ya viajó en un cambio anterior.
/// </para>
/// </summary>
public sealed record InvoicingAssignmentChange(
    Guid TenantId,
    Guid CompanyId,
    Guid? ReleasedConnectionId,
    Guid? AssignedConnectionId,
    Guid ActorId,
    long? ExpectedConnectionVersion = null);

/// <summary>
/// Un proveedor de facturación electrónica. Se registran varios (<c>IEnumerable&lt;IInvoicingProvider&gt;</c>); ninguno sabe
/// de los demás. Su adaptador vive en Bootstrapper.
/// </summary>
public interface IInvoicingProvider
{
    /// <summary>La clave que guarda <see cref="CompanyInvoicingProvider.ProviderKey"/>.</summary>
    string Key { get; }

    /// <summary>El nombre que ve la pantalla.</summary>
    string Name { get; }

    /// <summary>Las operaciones que este Proveedor de facturación registra cuando fallan y las credenciales que su adaptador enmascara.
    /// Sin miembro por defecto a propósito: un Proveedor de facturación nuevo no compila sin declararlo.</summary>
    InvoicingCallFailureProfile CallFailures { get; }

    /// <summary>Las conexiones del tenant con este proveedor, por nombre. Es lo que ofrece el selector y lo que decide qué proveedor es
    /// dueño de una conexión. Cada conexión listada es una conexión de Integraciones del tenant (<c>integrations.connections</c>): su
    /// borrado, su purga y la referencia de la asignación se apoyan en eso.</summary>
    Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Por conexión, los nombres de los pasos de configuración del proveedor que le faltan, en el orden de su asistente. Una
    /// conexión sin pasos faltantes lleva la lista vacía. Nunca incluye el paso «Empresa»: lo pone Invoicing.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken);

    /// <summary>
    /// Refleja el cambio en lo del proveedor que todavía lee la empresa de cada conexión (hasta que se retire lo viejo). Corre
    /// <b>dentro</b> de la transacción de Invoicing: si algo falla después, se deshace junto con la asignación.
    /// </summary>
    Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken);

    /// <summary>Los plazos del proveedor. Se copian a la factura al crearla: la regla de un reenvío vale con los que tenía el proveedor
    /// cuando se mandó la clave.</summary>
    InvoiceTimings Timings { get; }

    /// <summary>Lanza <see cref="InvoicingConnectionUnavailableException"/> si la conexión no se puede usar; no llama al proveedor. Lo usa
    /// un reenvío antes de tocar la fila: con la conexión inutilizable queda como estaba.</summary>
    Task EnsureConnectionUsableAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Sin armar nada ni llamar al proveedor: si esa conexión podría facturar un pedido en esa moneda. <c>null</c> = sí.</summary>
    Task<InvoicePreparationRefusal?> RefusalForAsync(
        Guid tenantId, Guid connectionId, string currency, CancellationToken cancellationToken);

    /// <summary>Arma la factura de un pedido con la conexión indicada: lo que falta, lo que no cuadra o las facturas listas (la del pedido
    /// primero). En <see cref="InvoicePreparationMode.Issue"/> puede escribir en el proveedor lo que la factura necesita antes de salir;
    /// nunca la crea. Lanza <see cref="InvoicingConnectionUnavailableException"/> si la conexión no se puede usar.</summary>
    Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken cancellationToken);

    /// <summary>Arma la factura de un cobro de proyecto sin escribir nada: ni en el proveedor ni en QEP. No mira las credenciales, para que la
    /// factura se vea aunque la conexión esté pausada. 403 y 404 del cobro los lanza Proyectos.</summary>
    Task<InvoicePreparation> PrepareProjectChargeAsync(ProjectChargePreparationRequest request, CancellationToken cancellationToken);

    /// <summary>Manda la factura con su clave de idempotencia. «No sé si salió» es un resultado
    /// (<see cref="InvoiceSendResult.NoAnswer"/>), no una excepción: el llamador lo guarda. Sin reintentos propios.</summary>
    Task<InvoiceSendResult> SendAsync(InvoiceSendRequest request, CancellationToken cancellationToken);

    /// <summary>Envía a la DIAN una factura ya creada.</summary>
    Task<InvoiceStampResult> SendToTaxAuthorityAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken);

    /// <summary>Consulta la factura: si existe, si está anulada y qué errores tiene.</summary>
    Task<InvoiceLookupResult> LookupAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken);

    /// <summary>El PDF de la factura, en bytes.</summary>
    Task<InvoicePdf> GetPdfAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken);
}

/// <summary>Una empresa del tenant tal como la pantalla de facturación la necesita.</summary>
public sealed record InvoicingCompanyRef(Guid Id, string Name, string TaxId, bool IsActive);

/// <summary>
/// Una llamada a un Proveedor de facturación que falló, lista para guardarse en <c>invoicing.call_failures</c> (spec 2026-12-16).
/// <paramref name="RequestCurl"/> es el <c>curl</c> reproducible de la petición, con las credenciales ya enmascaradas por el adaptador;
/// <paramref name="ResponseBody"/>, lo que contestó el Proveedor de facturación (nulo si no hubo respuesta). <paramref name="IdempotencyKey"/> y
/// <paramref name="ProviderInvoiceId"/> atan la fila a <c>invoicing.invoices</c>. Llevan datos del cliente: el <c>ToString</c> no los escribe.
/// </summary>
public sealed record InvoicingCallFailureReport(
    string ProviderKey,
    Guid ConnectionId,
    string Operation,
    string Method,
    string Path,
    int? Status,
    string Reason,
    string? IdempotencyKey,
    string? ProviderInvoiceId,
    string RequestCurl,
    string? ResponseBody)
{
    public override string ToString() => "InvoicingCallFailureReport { }";
}

/// <summary>El registro de las llamadas fallidas. Lo llama el adaptador de cada Proveedor de facturación en cada llamada que falla.
/// <b>No propaga sus propios errores</b>: quien lo llama está a punto de devolver el resultado real del Proveedor de facturación.</summary>
public interface IInvoicingCallFailureLog
{
    Task RecordAsync(InvoicingCallFailureReport report, CancellationToken cancellationToken);
}

/// <summary>Las llamadas fallidas (<c>invoicing.call_failures</c>), sólo lectura y sin tracking: la escritura es de
/// <see cref="IInvoicingCallFailureLog"/>. Todo filtra por <c>tenant_id</c>.</summary>
public interface IInvoicingCallFailureRepository
{
    /// <summary>La página pedida, de la más nueva a la más vieja, y el total con los mismos filtros. Un filtro nulo no se aplica.</summary>
    Task<(IReadOnlyList<InvoicingCallFailure> Items, int Total)> SearchAsync(
        Guid tenantId,
        string? providerKey,
        string? operation,
        int? status,
        DateTimeOffset? since,
        DateTimeOffset? until,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>La falla del tenant con ese id; con <paramref name="providerKey"/>, sólo si es de ese Proveedor de facturación.</summary>
    Task<InvoicingCallFailure?> FindAsync(Guid tenantId, Guid id, string? providerKey, CancellationToken cancellationToken);
}

/// <summary>Companies. Todas las empresas del tenant (activas e inactivas) y la búsqueda de una; nunca una de otro tenant.</summary>
public interface IInvoicingCompanyDirectory
{
    Task<IReadOnlyList<InvoicingCompanyRef>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<InvoicingCompanyRef?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
}

/// <summary>El repositorio de las asignaciones (<c>invoicing.company_providers</c>). Con tracking: el llamador modifica y guarda con
/// <see cref="IInvoicingUnitOfWork"/>. Todo filtra por <c>tenant_id</c>.</summary>
public interface ICompanyInvoicingProviderRepository
{
    Task<IReadOnlyList<CompanyInvoicingProvider>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<CompanyInvoicingProvider?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);

    /// <summary>La asignación que usa esa conexión, de la empresa que sea; nula si nadie la usa.</summary>
    Task<CompanyInvoicingProvider?> FindByConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    void Add(CompanyInvoicingProvider assignment);
}

public interface IInvoicingTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

public interface IInvoicingUnitOfWork
{
    /// <summary>Guarda. Traduce (en Infrastructure, por nombre de índice) la conexión que ya usa otra empresa a 409
    /// <c>invoicing.assignment.connection_taken</c> y la versión perdida a 412 <c>concurrency.conflict</c>.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Abre una transacción explícita sobre la conexión del módulo; los guardados se suman a ella y disponerla sin confirmar
    /// deshace todo. El proveedor se enrola en ella para escribir lo suyo en el mismo commit.</summary>
    Task<IInvoicingTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>El candado del Cobro de proyecto (<c>ProjectChargeInvoiceLock</c>, tarjeta 677), que también toma Proyectos al anularlo,
    /// anular su prefactura o escribirle la factura a mano. Exige la transacción de <see cref="BeginTransactionAsync"/>. Va antes que el de la asignación.</summary>
    Task LockProjectChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken);

    /// <summary>
    /// <c>pg_advisory_xact_lock(20261119, hashtext('{orderId}'))</c>. Exige una transacción abierta con
    /// <see cref="BeginTransactionAsync"/>: el candado se suelta con ella. Serializa dos «Generar factura» del mismo pedido: el segundo lee
    /// la factura que dejó el primero y no manda otra al proveedor.
    /// <para>
    /// Lo toman cuatro operaciones del mismo pedido: la emisión, el sellado, la resolución y la anulación. En tres de ellas el HTTP al
    /// proveedor corre <b>dentro</b> del candado, a propósito: preparar la factura puede escribir el cliente en el proveedor y eso no
    /// lleva clave de idempotencia, el envío a la DIAN no tiene un reclamo persistido, y la anulación decide y guarda con él lo que leyó.
    /// Sacarlo es un cambio de arquitectura que pide su propio spec.
    /// </para>
    /// <para>
    /// Costo aceptado: mientras dura la llamada la conexión del pool queda ocupada con la transacción abierta, y otra operación del
    /// mismo pedido espera, con el plazo de comando de Npgsql. Pedidos distintos no compiten.
    /// </para>
    /// </summary>
    Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>
    /// Toma, exclusivo y hasta el fin de la transacción, el candado de la asignación de cada empresa de <paramref name="companyIds"/>, en
    /// orden por id (dos cambios con empresas cruzadas no se abrazan). Quien emite una factura toma el compartido del mismo candado antes
    /// de leer con qué conexión factura la empresa: con el exclusivo en la mano, ninguna emisión a medias puede confirmar una factura
    /// abierta en la conexión que se suelta. Exige una transacción abierta (<see cref="BeginTransactionAsync"/>).
    /// </summary>
    Task LockAssignmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken);

    /// <summary>
    /// Toma, <b>compartido</b> y hasta el fin de la transacción, el candado de la asignación de la empresa
    /// (<c>BuildingBlocks.Infrastructure.InvoicingAssignmentLock</c>). La emisión lo toma después del candado del pedido y <b>antes</b> de
    /// leer con qué conexión factura la empresa, y lo sostiene hasta el commit de sus filas <c>Pending</c>: la reasignación de esa empresa
    /// toma el exclusivo, así que o espera a que la factura esté confirmada (y la ve abierta, 409) o la emisión espera y lee la conexión
    /// nueva. Dos emisiones de la misma empresa no hacen fila entre ellas. Exige una transacción abierta.
    /// <para>
    /// Un camino nuevo que cree facturas leyendo la asignación de la empresa tiene que tomarlo antes de leerla. Costo aceptado, como el de
    /// <see cref="LockOrderAsync"/>: la reasignación de esa empresa espera a las emisiones en curso mientras el proveedor prepara.
    /// </para>
    /// </summary>
    Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
}

/// <summary>Las facturas del módulo (<c>invoicing.invoices</c>). Con tracking: el llamador modifica y guarda con
/// <see cref="IInvoicingUnitOfWork"/>. Todo filtra por <c>tenant_id</c>.</summary>
public interface IInvoiceRepository
{
    /// <summary>Todas las filas del pedido (de los dos tipos y de todos los estados), de la más vieja a la más nueva.</summary>
    Task<IReadOnlyList<Invoice>> ListByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    /// <summary>Las filas del tenant con esos ids, en cualquier estado; las de otro tenant no salen. Sin ids, ninguna.</summary>
    Task<IReadOnlyList<Invoice>> ListByIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken);

    /// <summary>Todas las facturas de flete de esos pedidos del tenant, en cualquier estado. Sin pedidos, ninguna.</summary>
    Task<IReadOnlyList<Invoice>> ListFreightAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);

    /// <summary>Las facturas de la conexión que siguen abiertas (<c>Pending</c> o <c>Unknown</c>, <see cref="Invoice.IsOpen"/>), de la más
    /// vieja a la más nueva. Es lo que frena cambiar de proveedor a la empresa que factura con esa conexión.</summary>
    Task<IReadOnlyList<Invoice>> ListOpenByConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>De esos cobros de proyecto, los que tienen una factura viva: en cualquier estado salvo <c>Rejected</c>, <c>Failed</c> y
    /// <c>Annulled</c> (tarjeta 677). Sin seguimiento; sin cobros, ninguno.</summary>
    Task<IReadOnlyList<Guid>> ListLiveProjectChargeIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken);

    /// <summary>Los números de las facturas <c>Annulled</c> de ese cobro de proyecto (tarjeta 753). Sin seguimiento.</summary>
    Task<IReadOnlyList<string>> ListAnnulledProjectChargeNumbersAsync(
        Guid tenantId, Guid chargeId, CancellationToken cancellationToken);

    /// <summary>Todas las filas de ese Cobro de proyecto, en cualquier estado, de la más vieja a la más nueva. Con seguimiento.</summary>
    Task<IReadOnlyList<Invoice>> ListByProjectChargeAsync(
        Guid tenantId, Guid projectChargeId, CancellationToken cancellationToken);

    void Add(Invoice invoice);
}

/// <summary>Las tandas de facturación (<c>invoicing.invoice_batches</c>). Con tracking: el llamador guarda con
/// <see cref="IInvoicingUnitOfWork"/>. Todo filtra por <c>tenant_id</c>.</summary>
public interface IInvoiceBatchRepository
{
    void Add(InvoiceBatch batch);

    /// <summary>La tanda del tenant con sus pedidos, o <c>null</c> si no existe o es de otro tenant.</summary>
    Task<InvoiceBatch?> FindAsync(Guid tenantId, Guid batchId, CancellationToken cancellationToken);

    /// <summary>De esos pedidos, los que ya están en un ítem sin terminar (<c>Pending</c> o <c>Sending</c>). Sin tracking.</summary>
    Task<IReadOnlyList<Guid>> ListOpenOrderIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);

    /// <summary>La tanda que tiene a ese pedido sin terminar, o <c>null</c>.</summary>
    Task<Guid?> FindOpenBatchIdAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    /// <summary>La página pedida (<paramref name="page"/> desde 1) con sus pedidos, de la más nueva a la más vieja, y cuántas tandas
    /// tiene el tenant.</summary>
    Task<(IReadOnlyList<InvoiceBatch> Items, int Total)> SearchAsync(
        Guid tenantId, int page, int pageSize, CancellationToken cancellationToken);
}

/// <summary>El número de un pedido y el nombre de su cliente, como los muestra <c>/orders</c>.</summary>
public sealed record InvoicingOrderLabel(string OrderNumber, string? CustomerName);

/// <summary>Lo que Facturación electrónica necesita saber de un pedido para elegir con qué proveedor se factura: su moneda, la empresa de
/// su cuenta de cobro (<c>null</c> si no tiene) y su versión.</summary>
public sealed record InvoicingOrderRef(Guid OrderId, string Currency, Guid? CompanyId, long Version);

/// <summary>
/// Quotations. El pedido visto desde Facturación electrónica y su marca de «facturado» con el proveedor, el número y el id de la factura.
/// El adaptador (Bootstrapper) reenvía al contrato de pedidos de Quotations: Invoicing no referencia ese módulo. <c>provider</c> es la
/// clave de la factura (<see cref="Invoice.ProviderKey"/>), la misma con que se marcó el pedido siempre.
/// </summary>
public interface IInvoicingOrders
{
    /// <summary>El pedido o <c>null</c> si no es del tenant. Lanza los mismos 422 que la marca manual cuando el pedido no se puede
    /// facturar (anulado, ya facturado, sin pagar, sin datos del cliente).</summary>
    Task<InvoicingOrderRef?> FindForInvoicingAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    /// <summary>La versión actual del pedido, o <c>null</c> si no es del tenant. Sin las precondiciones de
    /// <see cref="FindForInvoicingAsync"/>: se usa después de crear la factura, cuando el pedido puede haber cambiado.</summary>
    Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

    /// <summary>Marca el pedido como facturado con el número de la factura y su id. Idempotente.</summary>
    Task MarkInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId, CancellationToken cancellationToken);

    /// <summary>Si el pedido ya está marcado como facturado con ese número. Sólo lee.</summary>
    Task<bool> IsMarkedInvoicedAsync(Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken);

    /// <summary>Quita la marca de facturado con ese número, porque la factura se anuló en el proveedor. Con otra marca, o sin ninguna, no
    /// hace nada.</summary>
    /// <returns>Si el pedido perdió la marca.</returns>
    Task<bool> UnmarkInvoicedAsync(
        Guid tenantId, Guid orderId, string provider, string number, Guid memberId, CancellationToken cancellationToken);

    /// <summary>El número y el cliente de estos pedidos, en lote, para pintar una tanda o la lista de facturas abiertas. Un id que no es
    /// del tenant no aparece. No se guardan en Invoicing: un pedido puede cambiar de cliente y la tanda mostraría el viejo.</summary>
    Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken);
}

/// <summary>El tipo de persona de la parte facturada, con los mismos nombres que el de Cotizaciones y el de cada proveedor: se traduce por
/// nombre.</summary>
public enum InvoicingPersonType
{
    Natural,
    Juridica,
}

/// <summary>El tipo de documento de la parte facturada, con los mismos nombres que el de Cotizaciones y el de cada proveedor: se traduce por
/// nombre.</summary>
public enum InvoicingIdentificationType
{
    Nit,
    Cc,
    Ce,
    Pasaporte,
    Nif,
    Nie,
    TaxId,
    CedFis,
    Dimex,
    CedJur,
}

/// <summary>A quién se le factura, ya resuelto por Cotizaciones y neutro del proveedor (tarjeta 731): los mismos datos que
/// <c>ExternalInvoicingParty</c>. Lleva datos del cliente: el <c>ToString</c> no los escribe.</summary>
public sealed record InvoicingBilledParty(
    bool IsFinalConsumer,
    InvoicingPersonType? PersonType,
    InvoicingIdentificationType? IdentificationType,
    string Identification,
    string Name,
    string? Address,
    Guid? CityId,
    Guid? DepartmentId,
    string? Country,
    string? Email,
    string? Phone,
    string? CityName,
    bool CountryPending)
{
    public override string ToString() => "InvoicingBilledParty { }";
}

/// <summary>La referencia de un cobro de proyecto, vista desde Facturación electrónica.</summary>
public sealed record InvoicingProjectChargeKey(Guid TenantId, Guid ProjectId, Guid ChargeId);

/// <summary>La foto de un cobro de proyecto, tomada una sola vez (tarjeta 731): con ella Facturación electrónica elige proveedor, dice lo que
/// falta y hace armar la factura, sin volver a leer. <paramref name="CompanyId"/> es la empresa que factura (<c>null</c> si no tiene).
/// <paramref name="CanBePrepared"/> es que está confirmado (<paramref name="IsConfirmed"/>) y tiene algo que facturar: uno cubierto del todo por el
/// anticipo está confirmado y no se arma, pero la empresa y su conexión se le siguen exigiendo. <paramref name="Blockers"/> son los códigos de
/// Proyectos; <paramref name="Missing"/> es eso y, en un cobro confirmado, lo que le falta al cliente. Lleva la cuenta bancaria y datos del
/// cliente: el <c>ToString</c> no los escribe.</summary>
public sealed record InvoicingProjectCharge(
    Guid ProjectId,
    Guid ChargeId,
    long Version,
    string Currency,
    DateOnly Today,
    Guid? CompanyId,
    decimal Base,
    decimal TaxAmount,
    decimal Total,
    bool CanBePrepared,
    bool IsConfirmed,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<InvoiceMissing> Missing,
    IReadOnlyList<InvoicingChargeLine> Lines,
    IReadOnlyList<InvoicingChargeWithholding> Withholdings,
    string? BankName,
    string? AccountNumber,
    InvoicingBilledParty BilledParty,
    Guid ResponsibleMemberId,
    string? ResponsibleName,
    string Observations)
{
    public override string ToString() => "InvoicingProjectCharge { }";
}

/// <summary>Una línea del cobro. <paramref name="Description"/> es el concepto del cobro y el tipo de servicio.</summary>
public sealed record InvoicingChargeLine(Guid VariantId, string Description, decimal Base, int TaxPercentage, decimal TaxAmount);

/// <summary>Una retención que aplica al cobro.</summary>
public sealed record InvoicingChargeWithholding(Guid TaxRateId, string Name, string Type, decimal Percentage, decimal Amount);

/// <summary>Proyectos y Cotizaciones. El cobro visto desde Facturación electrónica; el adaptador vive en Bootstrapper. Invoicing no
/// referencia esos módulos.</summary>
public interface IInvoicingProjectCharges
{
    /// <summary>403 sin el permiso de cobros y 404 sin el proyecto o el cobro los lanza Proyectos, igual que en todo lo de abajo. Es la única
    /// lectura de la foto del cobro.</summary>
    Task<InvoicingProjectCharge> GetAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken);

    Task EnsureAccessAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken);

    Task<long> GetVersionAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken);

    /// <summary>Si el cobro sigue confirmado. Sólo lee el cobro, no su foto.</summary>
    Task<bool> IsConfirmedAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken);

    /// <summary>Si el cobro lleva esa factura electrónica.</summary>
    Task<bool> IsMarkedInvoicedAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken);

    /// <summary>Antes de confirmar en el proveedor una anulación: lanza si Proyectos no va a dejar soltar esa factura.</summary>
    Task EnsureCanReleaseInvoiceAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken);

    /// <summary>La factura ya existe en el proveedor: el cobro queda facturado. Repetirlo no cambia nada.</summary>
    Task MarkInvoicedAsync(InvoicingProjectChargeKey key, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken);

    /// <summary>La factura quedó anulada: el cobro vuelve a cobrable. Si no la lleva, no cambia nada.</summary>
    Task ReleaseInvoiceAsync(InvoicingProjectChargeKey key, string number, CancellationToken cancellationToken);
}

/// <summary>El proyecto de un cobro y su nombre, vistos desde Facturación electrónica.</summary>
public sealed record InvoicingProjectChargeLabel(Guid ProjectId, string ProjectName);

/// <summary>Proyectos. A qué proyecto pertenece cada cobro, en lote, para nombrar las facturas abiertas; el adaptador vive en Bootstrapper.
/// <b>No autoriza</b> y nunca responde 403 ni 404: por eso no es un método de <see cref="IInvoicingProjectCharges"/>, que sí lo hace y que
/// además exige el proyecto en la clave.</summary>
public interface IInvoicingProjectChargeLabels
{
    /// <summary>Por id de cobro. Un cobro que no es de la empresa no aparece en el resultado.</summary>
    Task<IReadOnlyDictionary<Guid, InvoicingProjectChargeLabel>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken);
}

/// <summary>Auditoría atómica del módulo (ADR 0019): la entrada se acumula en el contexto de Invoicing y commitea o se deshace con el
/// cambio.</summary>
public interface IInvoicingAuditPublisher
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

    /// <summary>Como <see cref="Publish"/>, pero con el cuerpo ya armado: un objeto JSON con ids y estados (<paramref name="detailsJson"/>),
    /// que es lo que las entradas de las facturas guardan. Resultado siempre <c>success</c>. Nunca lleva la petición, el cliente ni la
    /// clave.</summary>
    void PublishDetails(
        Guid tenantId,
        Guid actorId,
        string action,
        string resourceType,
        string resourceId,
        string detailsJson,
        DateTimeOffset occurredAt);
}

/// <summary>Lo que pasó al facturar un pedido de una tanda. Una unión cerrada que decide el ejecutor y aplica el worker.</summary>
public abstract record InvoiceBatchItemOutcome
{
    private InvoiceBatchItemOutcome()
    {
    }

    /// <summary>La factura existe en el proveedor (creada, enviada a la DIAN, o rechazada por la DIAN pero creada): el número que le dio y su
    /// fila. <paramref name="OrderMarkFailed"/> dice que el pedido no se pudo marcar.</summary>
    public sealed record Invoiced(string Number, Guid? InvoiceId = null, bool OrderMarkFailed = false) : InvoiceBatchItemOutcome;

    /// <summary>El pedido no estaba en condiciones: no listo, ya facturado, anulado, sin pagar… No se llamó al proveedor para crear nada.</summary>
    public sealed record Skipped(string ErrorCode, IReadOnlyList<string> Missing) : InvoiceBatchItemOutcome;

    /// <summary>No se facturó y se sabe: el proveedor la rechazó por un dato, la conexión no sirve, quien la pidió ya no puede facturar o el
    /// envío se cortó antes de salir. <paramref name="InvoiceId"/> viene si quedó una fila. No se programa un reintento. Si el pedido ya tenía
    /// una factura por confirmar, <c>Unknown</c> o en camino, no es éste sino <see cref="ToConfirm"/>; si ya la tenía creada y no queda una
    /// de flete <c>Pending</c>, es <see cref="Invoiced"/>. Es también el de un pedido cuya factura existe y cuya de flete sigue
    /// <c>Pending</c>: va sin <paramref name="InvoiceId"/> y con <c>invoicing.invoice.freight_pending</c>.</summary>
    public sealed record Failed(string ErrorCode, Guid? InvoiceId = null) : InvoiceBatchItemOutcome;

    /// <summary>Se mandó (o se está mandando) y no se sabe si el proveedor la creó: la fila sigue viva con la misma clave y la decide una
    /// persona. <paramref name="ErrorCode"/> es el de la fila o, si este reenvío no se pudo hacer, el motivo.</summary>
    public sealed record ToConfirm(Guid InvoiceId, string? ErrorCode) : InvoiceBatchItemOutcome;
}

/// <summary>
/// Factura un pedido de una tanda <b>como la persona que la pidió</b>. El adaptador (Bootstrapper) resuelve los permisos que esa persona
/// tiene <b>ahora</b>, corre <see cref="IssueInvoiceCommand"/> con ellos y traduce el resultado o la excepción a un
/// <see cref="InvoiceBatchItemOutcome"/>. Nunca lanza por el pedido: lo que pasa con un pedido es un resultado, no una excepción.
/// </summary>
public interface IInvoiceBatchItemInvoker
{
    /// <param name="payments">Las formas de pago elegidas al pedir la tanda de un pedido; <c>null</c> usa la propuesta de la cuenta de
    /// cobro.</param>
    Task<InvoiceBatchItemOutcome> InvokeAsync(
        Guid tenantId,
        Guid requestedBy,
        Guid orderId,
        IReadOnlyList<InvoicePaymentInput>? payments,
        CancellationToken cancellationToken);
}

/// <summary>
/// Quotations. Entregar el PDF de una factura al WhatsApp del cliente del pedido. El adaptador (Bootstrapper) sólo reenvía al contrato de
/// Quotations: canal, teléfono, plantilla y copia pública son de Quotations y este módulo no los conoce. Los errores de dominio
/// (<c>invoice.whatsapp.*</c>) salen tal cual.
/// </summary>
public interface IInvoiceWhatsApp
{
    /// <summary>Manda la factura. El PDF viaja en memoria: ni este módulo ni este puerto lo guardan.</summary>
    Task SendAsync(
        Guid tenantId, Guid orderId, string invoiceNumber, decimal? invoiceTotal, ReadOnlyMemory<byte> pdf, CancellationToken cancellationToken);

    /// <summary>Si hoy se podría mandar (canal que se resuelve y cliente con teléfono). Que falte algo (sin canal, sin teléfono) responde
    /// <c>false</c>; una falla de infraestructura sí lanza, y quien la llama (la lista) decide qué hacer con ella.</summary>
    Task<bool> CanSendAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);
}
