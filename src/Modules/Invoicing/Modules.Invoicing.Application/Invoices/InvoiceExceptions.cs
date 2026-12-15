using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>
/// 409 <c>invoicing.connection_unavailable</c>: la conexión del proveedor no se puede usar (pausada, con la clave rechazada, ilegible…) o el
/// proveedor de la factura ya no está registrado. La lanza el adaptador del proveedor antes de llamar a su API; el motivo viaja en el
/// mensaje, para que quien lo lee sepa qué arreglar.
/// </summary>
public sealed class InvoicingConnectionUnavailableException(string message, Exception? innerException = null)
    : ResourceConflictException(InvoicingErrorCodes.ConnectionUnavailable, message, innerException);

/// <summary>Un faltante tal como la pantalla lo dibuja: el código lo traduce ella.</summary>
public sealed record InvoiceMissingDto(string Code, string? Reference, string? Label);

/// <summary>
/// 422 <c>invoicing.invoice.not_ready</c>: el pedido no está listo y <c>details.missing</c> trae <b>todo</b> lo que falta, junto. Nada salió
/// al proveedor.
/// </summary>
public sealed class InvoiceNotReadyException(IReadOnlyList<InvoiceMissing> missing)
    : DomainException(InvoicingErrorCodes.InvoiceNotReady, "The order is not ready to be invoiced."),
      IHasProblemExtensions
{
    /// <summary>Lo que falta, para quien lo necesite sin pasar por el 422 (la tanda de facturación guarda sus códigos).</summary>
    public IReadOnlyList<InvoiceMissing> Missing { get; } = missing;

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["details"] = new { missing = missing.Select(value => new InvoiceMissingDto(value.Code, value.Reference, value.Label)).ToArray() },
    };
}

/// <summary>422 <c>invoicing.invoice.totals_mismatch</c> antes de crear: los ítems no cuadran con el pedido; <c>details</c> trae los dos
/// valores.</summary>
public sealed class InvoiceTotalsMismatchException(decimal qepTotal, decimal computedTotal)
    : DomainException(InvoicingErrorCodes.InvoiceTotalsMismatch, "The items of the order do not add up to its total."),
      IHasProblemExtensions
{
    public decimal QepTotal { get; } = qepTotal;

    public decimal ComputedTotal { get; } = computedTotal;

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["details"] = new { qepTotal, computedTotal },
    };
}

/// <summary>
/// 422: no se pudo confirmar la anulación y no cambió nada. <paramref name="code"/> es <c>invoicing.invoice.annulment_unverifiable</c> (una
/// factura sin resolver o sin id del proveedor), <c>invoicing.invoice.not_annulled</c> o <c>invoicing.invoice.annulment_unclear</c>
/// (respuesta no reconocida o contradictoria). <c>details</c> dice cuál factura (<c>kind</c> y <c>number</c>), para que la pantalla la
/// nombre.
/// </summary>
public sealed class InvoiceAnnulmentRejectedException(string code, InvoiceKind kind, string? number)
    : DomainException(code, "The annulment of the invoice could not be confirmed; nothing changed."),
      IHasProblemExtensions
{
    public InvoiceKind Kind { get; } = kind;

    public string? Number { get; } = number;

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["details"] = new { kind = kind.ToString(), number },
    };
}
