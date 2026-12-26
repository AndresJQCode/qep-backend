using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>Si el pedido lleva la marca de su factura. Lo comparten la recuperación de una tanda y las respuestas con las filas de un
/// pedido (lista, sellar, resolver y anulación), para que avisen igual.</summary>
public static partial class InvoiceOrderMark
{
    // Lo más que se espera por la marca: en el apagado, el resultado de un pedido tiene que alcanzar a guardarse.
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Si una lectura confirma que el pedido está marcado con ese número y ese proveedor. Sólo lee, con 5 s de plazo. Si falla o
    /// vence no hay confirmación: la excepción va a <paramref name="onFailure"/> y responde <c>false</c>. La cancelación de quien llama sí
    /// sube.</summary>
    public static Task<bool> IsConfirmedAsync(
        IInvoicingOrders orders,
        Guid tenantId,
        Guid orderId,
        string providerKey,
        string number,
        Action<Exception> onFailure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orders);
        return IsConfirmedAsync(
            token => orders.IsMarkedInvoicedAsync(tenantId, orderId, providerKey, number, token), onFailure, cancellationToken);
    }

    /// <summary>Lo mismo con la lectura de la marca que sea: la de un pedido o la de un Cobro (tarjeta 677).</summary>
    public static async Task<bool> IsConfirmedAsync(
        Func<CancellationToken, Task<bool>> read, Action<Exception> onFailure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(onFailure);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ReadTimeout);
        try
        {
            return await read(limit.Token);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            onFailure(exception);
            return false;
        }
    }

    /// <summary>El <c>orderMarkFailed</c> de una fila que se devuelve al leer: la del pedido, que existe en el proveedor y tiene número,
    /// cuando el pedido no confirma la marca. Con el pedido en una tanda sin terminar (<paramref name="queued"/>) no se pregunta ni se avisa:
    /// el worker puede estar marcándolo. La de flete nunca marca el pedido. El log lleva sólo el tipo de la excepción.</summary>
    internal static async Task<bool> IsMissingAsync(
        IInvoicingOrders orders, Invoice row, bool queued, ILogger logger, CancellationToken cancellationToken) =>
        !queued
        && row is
        {
            Kind: InvoiceKind.Order,
            OrderId: { } orderId,
            Status: InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected,
            Number: { } number,
        }
        && !await IsConfirmedAsync(
            orders,
            row.TenantId,
            orderId,
            row.ProviderKey,
            number,
            exception => LogReadFailed(logger, exception.GetType().Name),
            cancellationToken);

    /// <summary>
    /// El <c>canConfirmAnnulment</c> de una fila: sólo la del pedido, y nunca mientras una tanda sin terminar lo tenga. Vigente, si toda
    /// factura vigente de <paramref name="rows"/> se puede verificar contra el proveedor (creada y con id); ya <c>Annulled</c>, si el pedido
    /// sigue marcado (<paramref name="orderUnmarkFailed"/>): ahí la acción reintenta la marca.
    /// </summary>
    internal static bool CanConfirmAnnulment(
        Invoice row, IReadOnlyList<Invoice> rows, bool queued, bool orderUnmarkFailed)
    {
        if (queued || row.Kind != InvoiceKind.Order)
        {
            return false;
        }

        return row.IsLive
            ? rows.Where(value => value.IsLive).All(value => value.IsAnnulmentVerifiable)
            : row.Status == InvoiceStatus.Annulled && orderUnmarkFailed;
    }

    /// <summary>El <c>orderUnmarkFailed</c> de una fila: la del pedido, <c>Annulled</c> y con número, cuando el pedido todavía lleva la
    /// marca de ese número. Sin confirmación (la lectura falla o vence) responde <c>false</c>.</summary>
    internal static async Task<bool> IsStillMarkedAfterAnnulmentAsync(
        IInvoicingOrders orders, Invoice row, ILogger logger, CancellationToken cancellationToken) =>
        row is { Kind: InvoiceKind.Order, OrderId: { } orderId, Status: InvoiceStatus.Annulled, Number: { } number }
        && await IsConfirmedAsync(
            orders,
            row.TenantId,
            orderId,
            row.ProviderKey,
            number,
            exception => LogUnmarkReadFailed(logger, exception.GetType().Name),
            cancellationToken);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Reading whether the order carries its invoice failed ({ExceptionType}); the row says the order is not marked.")]
    private static partial void LogReadFailed(ILogger logger, string exceptionType);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Reading whether the order still carries its annulled invoice failed ({ExceptionType}); the row does not flag it.")]
    private static partial void LogUnmarkReadFailed(ILogger logger, string exceptionType);
}
