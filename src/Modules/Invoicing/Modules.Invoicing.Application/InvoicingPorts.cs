using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

// Spec 2026-12-15 §2: los puertos de Invoicing. Invoicing no ve a ningún proveedor de facturación ni a Companies: proveedores,
// conexiones, pasos, facturas abiertas y empresas entran por estos puertos, y sus adaptadores viven en src/Bootstrapper
// (InvoicingLayerTests). Invoicing nunca pregunta por un proveedor concreto.

/// <summary>Una conexión de un proveedor de facturación del tenant: el nombre que le puso quien la creó.</summary>
public sealed record InvoicingConnectionRef(Guid Id, string Name);

/// <summary>Una factura que todavía no terminó de salir. <paramref name="Status"/> es <c>"Sending"</c> (saliendo) o <c>"ToConfirm"</c> (no
/// se sabe si salió); <paramref name="OrderNumber"/> es el que muestra <c>/orders</c>, nulo si el pedido ya no está.</summary>
public sealed record InvoicingOpenInvoice(Guid OrderId, string? OrderNumber, InvoicingOpenInvoiceStatus Status);

/// <summary>
/// Lo que el proveedor tiene que reflejar de un cambio de asignación: las conexiones <b>suyas</b> que se sueltan y que se asignan a la
/// empresa. Cada proveedor recibe sólo las suyas (<see cref="AssignmentWriter"/> las reparte por la clave de cada uno).
/// <paramref name="ActorId"/> es quien lo pidió: el proveedor lo deja en su propia auditoría y no lo lee de la petición, porque corre en
/// otro ámbito de servicios.
/// </summary>
public sealed record InvoicingAssignmentChange(
    Guid TenantId, Guid CompanyId, Guid? ReleasedConnectionId, Guid? AssignedConnectionId, Guid ActorId);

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

    /// <summary>Las conexiones del tenant con este proveedor, por nombre. Es lo que ofrece el selector y lo que decide qué proveedor es
    /// dueño de una conexión.</summary>
    Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Por conexión, los nombres de los pasos de configuración del proveedor que le faltan, en el orden de su asistente. Una
    /// conexión sin pasos faltantes lleva la lista vacía. Nunca incluye el paso «Empresa»: lo pone Invoicing.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken);

    /// <summary>Las facturas de esa conexión que están en envío o por confirmar; vacía si ninguna.</summary>
    Task<IReadOnlyList<InvoicingOpenInvoice>> ListOpenInvoicesAsync(
        Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>
    /// Refleja el cambio en lo del proveedor que todavía lee la empresa de cada conexión (hasta que se retire lo viejo). Corre
    /// <b>dentro</b> de la transacción de Invoicing: si algo falla después, se deshace junto con la asignación.
    /// </summary>
    Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken);

    /// <summary>Los plazos del proveedor. Se copian a la factura al crearla: la regla de un reenvío vale con los que tenía el proveedor
    /// cuando se mandó la clave.</summary>
    InvoiceTimings Timings { get; }

    /// <summary>Arma la factura de un pedido con la conexión indicada: lo que falta, lo que no cuadra o las facturas listas (la del pedido
    /// primero). En <see cref="InvoicePreparationMode.Issue"/> puede escribir en el proveedor lo que la factura necesita antes de salir;
    /// nunca la crea. Lanza <see cref="InvoicingConnectionUnavailableException"/> si la conexión no se puede usar.</summary>
    Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken cancellationToken);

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
}
