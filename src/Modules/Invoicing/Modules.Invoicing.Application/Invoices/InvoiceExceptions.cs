using BuildingBlocks.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>
/// 409 <c>invoicing.connection_unavailable</c>: la conexión del proveedor no se puede usar (pausada, con la clave rechazada, ilegible…).
/// La lanza el adaptador del proveedor antes de llamar a su API; el motivo viaja en el mensaje, para que quien lo lee sepa qué arreglar.
/// </summary>
public sealed class InvoicingConnectionUnavailableException(string message, Exception? innerException = null)
    : ResourceConflictException(InvoicingErrorCodes.ConnectionUnavailable, message, innerException);
