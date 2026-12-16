using System.Text.Json;
using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Lo que comparten los casos de uso de facturación: la doble capa de autorización, el proveedor de cada fila, la auditoría y la
/// lectura de las filas de un pedido.</summary>
internal static class InvoiceSupport
{
    /// <summary>Tenant de la ruta, permiso <c>invoicing.invoice.issue</c> (o su alias) y módulo <c>invoicing</c> (o su alias): 403, nunca
    /// 404.</summary>
    public static Task AuthorizeAsync(
        IExecutionContext executionContext,
        ITenantModules tenantModules,
        InvoicingAccess access,
        Guid tenantId,
        CancellationToken cancellationToken) =>
        InvoicingAuthorization.EnsureAsync(executionContext, tenantModules, access, tenantId, InvoicingPermissions.InvoiceIssue, cancellationToken);

    /// <summary>
    /// El proveedor con que se pidió esa fila (<see cref="Invoice.ProviderKey"/>): todo lo que vuelve a hablar con el proveedor sobre una fila
    /// que ya existe lo resuelve así, nunca por la asignación vigente de la empresa, que pudo cambiar. Un proveedor que ya no está
    /// registrado es 409 <c>invoicing.connection_unavailable</c>, no un 500.
    /// </summary>
    public static IInvoicingProvider ProviderOf(IEnumerable<IInvoicingProvider> providers, string providerKey) =>
        providers.FirstOrDefault(provider => string.Equals(provider.Key, providerKey, StringComparison.Ordinal))
        ?? throw new InvoicingConnectionUnavailableException(
            $"The invoicing provider '{providerKey}' of the invoice is not available (not_registered).");

    // Los 422 de «no hay con qué facturar», los mismos al generar y en la vista previa.
    public static InvoicingDomainException NoCompany() =>
        new(InvoicingErrorCodes.InvoiceNoCompany, "The billing account of the order has no company.");

    public static InvoicingDomainException NoConnection() =>
        new(InvoicingErrorCodes.InvoiceNoConnection, "No invoicing connection is configured to invoice with the company of the order.");

    public static InvoicingDomainException RefusedBy(InvoicePreparationRefusal reason) =>
        reason == InvoicePreparationRefusal.CurrencyUnsupported
            ? new(InvoicingErrorCodes.InvoiceCurrencyUnsupported, "Only orders in Colombian pesos can be invoiced.")
            : NoConnection();

    /// <summary>El proveedor de una fila como la pantalla lo nombra. Uno que ya no está registrado se nombra con su clave: una factura vieja
    /// de un proveedor retirado se sigue leyendo (a diferencia de <see cref="ProviderOf"/>, que es para hablar con él).</summary>
    public static InvoicingProviderRefDto ProviderRefOf(IEnumerable<IInvoicingProvider> providers, string providerKey) =>
        new(providerKey,
            providers.FirstOrDefault(provider => string.Equals(provider.Key, providerKey, StringComparison.Ordinal))?.Name ?? providerKey);

    /// <summary>La factura tal como el proveedor la conoce: <b>siempre</b> de la fila (su conexión y su id).</summary>
    public static InvoiceProviderRef RefOf(Invoice row) => new(row.TenantId, row.ConnectionId, row.ProviderInvoiceId!);

    /// <summary>
    /// La fila de ese pedido y tenant que tiene PDF en el proveedor (<see cref="Invoice.HasPdf"/>), o 404
    /// <c>invoicing.invoice.not_found</c>: otro pedido, otro tenant, rechazada, pendiente o resuelta a mano sin id son lo mismo, y nunca se
    /// llama al proveedor.
    /// </summary>
    public static async Task<Invoice> FindWithPdfAsync(
        IInvoiceRepository invoices, Guid tenantId, Guid orderId, Guid invoiceId, CancellationToken cancellationToken) =>
        (await invoices.ListByOrderAsync(tenantId, orderId, cancellationToken))
            .FirstOrDefault(value => value.Id == invoiceId && value.HasPdf)
        ?? throw new ResourceNotFoundException(
            InvoicingErrorCodes.InvoiceNotFound, "The order has no invoice with a PDF under that id.");

    /// <summary>El PDF de la fila, pedido al proveedor de la fila con la conexión de la fila. Lo comparten la descarga y el envío por
    /// WhatsApp.</summary>
    public static async Task<ReadOnlyMemory<byte>> LoadPdfAsync(
        IEnumerable<IInvoicingProvider> providers, Invoice row, CancellationToken cancellationToken) =>
        (await ProviderOf(providers, row.ProviderKey).GetPdfAsync(RefOf(row), cancellationToken)).Content;

    public static InvoiceKind ParseKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? InvoiceKind.Order : Enum.Parse<InvoiceKind>(kind, ignoreCase: true);

    public static bool IsKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind) || Enum.TryParse<InvoiceKind>(kind, ignoreCase: true, out _);

    /// <summary>La fila que cuenta de cada tipo: la vigente si la hay y, si no, la última (una <c>Rejected</c> sigue a la vista para que la
    /// pantalla muestre el rechazo). Primero la del pedido.</summary>
    public static IReadOnlyList<Invoice> Current(IEnumerable<Invoice> rows) =>
        [
            .. rows
                .GroupBy(row => row.Kind)
                .Select(group => group.Where(row => row.IsLive).OrderByDescending(row => row.CreatedAt).FirstOrDefault()
                    ?? group.OrderByDescending(row => row.CreatedAt).First())
                .OrderBy(row => row.Kind),
        ];

    /// <summary>Si es la de flete y la del pedido sigue abierta (<c>Pending</c> o <c>Unknown</c>): sólo sale después de que la del pedido
    /// existe, así que nunca salió y no hay nada que mirar en el proveedor.</summary>
    public static bool IsFreightWaitingForTheOrder(Invoice row, IEnumerable<Invoice> rows) =>
        row.Kind == InvoiceKind.Freight && rows.Any(value => value is { Kind: InvoiceKind.Order, IsOpen: true });

    /// <summary>El código <c>invoicing.invoice.*</c> de un intento que no se sabe cómo terminó. Lo que el tenant no puede corregir (una
    /// petición que seguro no salió, o la misma clave todavía en curso en el proveedor) cae en <c>unavailable</c>: quien lo arregla lo ve en
    /// Grafana.</summary>
    public static string TransientCodeOf(InvoiceNoAnswerReason reason) => reason switch
    {
        InvoiceNoAnswerReason.Timeout => InvoicingErrorCodes.InvoiceTimeout,
        InvoiceNoAnswerReason.Network => InvoicingErrorCodes.InvoiceNetwork,
        InvoiceNoAnswerReason.RateLimited => InvoicingErrorCodes.InvoiceRateLimited,
        _ => InvoicingErrorCodes.InvoiceUnavailable,
    };

    /// <summary>El código con que la fila guarda el rechazo del proveedor.</summary>
    public static string RejectionCodeOf(InvoiceRejection kind) => kind switch
    {
        InvoiceRejection.PaymentsTotal => InvoicingErrorCodes.InvoiceTotalsMismatch,
        InvoiceRejection.ProviderOutage => InvoicingErrorCodes.InvoiceProviderService,
        InvoiceRejection.CredentialsRejected => InvoicingErrorCodes.ConnectionUnavailable,
        _ => InvoicingErrorCodes.InvoiceRejected,
    };

    /// <summary>Auditoría atómica, en el mismo guardado que el cambio. Lleva el id del pedido, el tipo y, si hay, el número y el código de
    /// error: nunca la petición, el cliente ni la clave.</summary>
    public static void Audit(
        IInvoicingAuditPublisher publisher,
        IExecutionContext executionContext,
        Invoice invoice,
        string action,
        DateTimeOffset now,
        string? outcome = null,
        string? fromStatus = null) =>
        publisher.PublishDetails(
            invoice.TenantId,
            executionContext.SubjectId,
            action,
            InvoicingAuditActions.InvoiceResourceType,
            invoice.Id.ToString(),
            JsonSerializer.Serialize(new
            {
                orderId = invoice.OrderId,
                kind = invoice.Kind.ToString(),
                status = invoice.Status.ToString(),
                number = invoice.Number,
                errorCode = invoice.ErrorCode,
                outcome,
                fromStatus,
            }),
            now);

    /// <summary>El id con que se marca el pedido: el del proveedor o, en una resuelta a mano (sin id), el número.</summary>
    public static string ExternalIdOf(Invoice invoice) => invoice.ProviderInvoiceId ?? invoice.Number!;
}
