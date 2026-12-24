using Microsoft.Extensions.Logging;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>
/// El <see cref="InvoiceDto"/> de la factura de un cobro, el mismo en todas sus rutas (tarjeta 677): lee si el cobro la lleva, con el plazo de
/// <see cref="InvoiceOrderMark"/>, y con eso dice <c>orderMarkFailed</c>, <c>orderUnmarkFailed</c> y <c>canConfirmAnnulment</c>. Los nombres
/// <c>order…</c> hablan aquí del cobro. No hay tandas, flete ni WhatsApp.
/// </summary>
public sealed partial class ProjectChargeInvoiceView(
    IInvoicingProjectCharges charges, InvoiceDtoReader reader, ILogger<ProjectChargeInvoiceView> logger)
{
    public async Task<InvoiceDto> ToDtoAsync(
        Guid tenantId, Guid projectId, Invoice row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        var chargeId = row.ProjectChargeId!.Value;
        var orderMarkFailed = row is
        {
            Status: InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected,
            Number: { } created,
        } && !await IsMarkedAsync(created);
        var orderUnmarkFailed = row is { Status: InvoiceStatus.Annulled, Number: { } annulled } && await IsMarkedAsync(annulled);
        var canConfirmAnnulment = row.IsLive ? row.IsAnnulmentVerifiable : orderUnmarkFailed;
        return InvoiceDto.From(
            row, reader, now, orderMarkFailed, canConfirmAnnulment: canConfirmAnnulment, orderUnmarkFailed: orderUnmarkFailed);

        Task<bool> IsMarkedAsync(string number) => InvoiceOrderMark.IsConfirmedAsync(
            token => charges.IsMarkedInvoicedAsync(tenantId, projectId, chargeId, number, token),
            exception => LogReadFailed(logger, exception.GetType().Name),
            cancellationToken);
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Reading whether the project charge carries its invoice failed ({ExceptionType}); the row says it does not.")]
    private static partial void LogReadFailed(ILogger logger, string exceptionType);
}
