using BuildingBlocks.Application;
using Modules.Integrations.Domain;

namespace Modules.Integrations.Application;

/// <summary>Si una conexión tiene facturas electrónicas emitidas o por confirmar. Integrations no ve Facturación electrónica
/// (<c>IntegrationsLayerTests</c>): el adaptador vive en Bootstrapper.</summary>
public interface IConnectionInvoiceUsage
{
    /// <summary>Lectura suelta, sin candado: para avisar antes de abrir la transacción.</summary>
    Task<bool> HasInvoicesAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Exige la transacción de <see cref="IIntegrationsUnitOfWork.BeginTransactionAsync"/>. Antes de leer toma, exclusivo y hasta
    /// el fin de esa transacción, el candado de la asignación de la empresa que factura con la conexión (si alguna): una emisión en curso
    /// con esa conexión termina de guardar su factura y se ve, o espera y no la crea con la conexión borrada. Sin empresa que facture con
    /// ella serializa contra una asignación en curso: si alguna confirma mientras espera, 412 <c>concurrency.conflict</c>.</summary>
    Task<bool> HasInvoicesHoldingAssignmentAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);
}

/// <summary>409 integrations.connection.has_invoices: las facturas emitidas o por confirmar se consultan con la conexión.</summary>
public sealed class ConnectionHasInvoicesException(string message)
    : ResourceConflictException(IntegrationsErrorCodes.HasInvoices, message);
