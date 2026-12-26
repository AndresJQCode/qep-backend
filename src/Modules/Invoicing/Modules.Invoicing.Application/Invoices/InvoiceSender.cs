using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>Cómo quedó la fila después de anotar lo que contestó el proveedor.</summary>
public enum InvoiceSendOutcome
{
    Created,
    Rejected,

    /// <summary>Sigue <c>Pending</c>: por confirmar, o la petición seguro no salió.</summary>
    Unconfirmed,
}

/// <summary>
/// El envío de una factura al proveedor y el registro de lo que contesta, el único camino de una factura de pedido o de Cobro (tarjeta 677):
/// la clasificación de un envío sin respuesta vive en un solo sitio.
/// </summary>
public sealed partial class InvoiceSender(
    IEnumerable<IInvoicingProvider> providers,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IExecutionContext executionContext,
    IClock clock,
    ILogger logger)
{
    /// <summary>
    /// Manda la petición de la fila. Si el proveedor rechaza los pagos por redondeo y propone la petición ajustada, se guarda antes de salir
    /// (si el proceso muere en medio, la reanudación manda esos bytes con esa clave) y sale una sola vez: lo que conteste es el resultado.
    /// <paramref name="waiting"/> son las otras filas de la misma emisión, que esperan a ésta: se les renueva el reclamo.
    /// </summary>
    public async Task<InvoiceSendResult> PostAsync(
        Invoice row, IReadOnlyCollection<Invoice> waiting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(waiting);
        var provider = InvoiceSupport.ProviderOf(providers, row.ProviderKey);
        var result = await SendAsync();
        if (result is not InvoiceSendResult.Rejected { Kind: InvoiceRejection.PaymentsTotal, AdjustedPayload: { } adjusted }
            || row.UnansweredAt is not null)
        {
            return result;
        }

        var now = clock.UtcNow;
        row.ResendAdjusted(adjusted, now);
        foreach (var other in waiting.Where(value => value != row && value.Status == InvoiceStatus.Pending))
        {
            other.RenewClaim(now);
        }

        InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoicePaymentsAdjusted, now);
        // Registra una respuesta ya recibida: no se cancela con el token del llamador.
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
        return await SendAsync();

        Task<InvoiceSendResult> SendAsync() => provider.SendAsync(
            new InvoiceSendRequest(row.TenantId, row.ConnectionId, row.RequestJson, row.IdempotencyKey), cancellationToken);
    }

    /// <summary>
    /// Anota el resultado en la fila y lo audita; <b>no guarda</b>: quien llama guarda junto con lo que eso arrastre.
    /// <paramref name="sourceChanged"/> dice, ya con la factura creada, si el pedido o el Cobro cambió mientras el proveedor contestaba.
    /// </summary>
    public async Task<InvoiceSendOutcome> RecordAsync(
        Invoice row,
        InvoiceSendResult result,
        Func<CancellationToken, Task<bool>> sourceChanged,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(sourceChanged);
        switch (result)
        {
            case InvoiceSendResult.Created created:
                row.MarkCreated(created.ProviderInvoiceId, created.Number, created.Total, created.TaxAuthorityId, now);
                if (await ChangedOrUnreadableAsync(sourceChanged, cancellationToken))
                {
                    // Cambió mientras el proveedor creaba la factura: la pantalla lo avisa para que alguien revise.
                    row.MarkOrderChanged();
                }

                InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceCreated, now);
                return InvoiceSendOutcome.Created;

            case InvoiceSendResult.Rejected rejected:
                var serviceOutage = rejected.Kind == InvoiceRejection.ProviderOutage;
                var alreadyUnanswered = row.UnansweredAt is not null;
                var isRejected = row.RecordRejection(
                    InvoiceSupport.RejectionCodeOf(rejected.Kind),
                    rejected.ErrorDetail,
                    rejected.ExpectedPaymentsTotal,
                    serviceOutage,
                    now);
                if (isRejected)
                {
                    InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceRejected, now);
                    return InvoiceSendOutcome.Rejected;
                }

                // Queda por confirmar. Se audita la primera vez, y cada rechazo de datos retenido por un envío anterior sin respuesta; otra
                // caída de servicio sobre una que ya lo estaba no agrega nada.
                if (!alreadyUnanswered || !serviceOutage)
                {
                    InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceUnanswered, now);
                }

                return InvoiceSendOutcome.Unconfirmed;

            case InvoiceSendResult.NoAnswer noAnswer:
                // El motivo queda en la fila para que la pantalla le diga al tenant qué pasó. En los dos casos sigue Pending, se suelta el
                // reclamo y el reenvío manda lo mismo con la misma clave.
                var errorCode = InvoiceSupport.TransientCodeOf(noAnswer.Reason);
                if (!noAnswer.MayHaveLeft)
                {
                    row.MarkTransient(errorCode, now);
                }
                else if (row.MarkUnanswered(errorCode, null, now))
                {
                    InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceUnanswered, now);
                }

                return InvoiceSendOutcome.Unconfirmed;

            default:
                throw new InvalidOperationException("Unknown invoice result.");
        }
    }

    // El proveedor ya creó la factura: un fallo al leer de dónde salió no puede perder esa respuesta, que todavía no está guardada. Sin poder
    // comprobarlo se trata como si hubiera cambiado, para que alguien revise. También la cancelación; el log lleva sólo el tipo.
    private async Task<bool> ChangedOrUnreadableAsync(Func<CancellationToken, Task<bool>> sourceChanged, CancellationToken cancellationToken)
    {
        try
        {
            return await sourceChanged(cancellationToken);
        }
        catch (Exception exception)
        {
            LogSourceUnreadable(logger, exception.GetType().Name);
            return true;
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Reading the source after the provider created the invoice failed ({ExceptionType}); it is saved as changed.")]
    private static partial void LogSourceUnreadable(ILogger logger, string exceptionType);
}
