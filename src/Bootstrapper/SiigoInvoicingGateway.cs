using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Integrations.Domain;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Siigo.Application;
using Modules.Siigo.Application.CallFailures;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Domain;

namespace Bootstrapper;

/// <summary>
/// El adaptador de <see cref="ISiigoInvoicing"/> (spec 2026-12-15): las rutas viejas de facturas, tandas y llamadas fallidas despachan los casos de uso de
/// Facturación electrónica, mapean sus respuestas a los DTO de Siigo y traducen sus errores a los códigos <c>siigo.*</c>
/// (<see cref="SiigoLegacyCodes"/>). Es una traducción en el borde: <see cref="Translate"/> sólo toca lo que reconoce como de
/// Facturación electrónica y lo demás sube tal cual, con el mismo status por <c>ApiExceptionHandler</c> y las mismas extensiones.
/// </summary>
internal sealed class SiigoInvoicingGateway(IRequestDispatcher dispatcher, IInvoiceBatchRepository batches) : ISiigoInvoicing
{
    private const string InvoicingPrefix = "invoicing.";

    public Task<IReadOnlyList<SiigoInvoiceDto>> ListAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        Translating(async () => Map(await dispatcher.QueryAsync(new GetInvoicesQuery(tenantId, orderId), cancellationToken)));

    public Task<SiigoInvoiceDto> StampAsync(Guid tenantId, Guid orderId, string? kind, CancellationToken cancellationToken) =>
        Translating(async () => Map(await dispatcher.SendAsync(new StampInvoiceCommand(tenantId, orderId, kind), cancellationToken)));

    public Task<SiigoInvoiceDto> ResolveAsync(
        Guid tenantId, Guid orderId, string? kind, string? outcome, string? number, CancellationToken cancellationToken) =>
        Translating(async () => Map(await dispatcher.SendAsync(
            new ResolveInvoiceCommand(tenantId, orderId, kind, outcome, number), cancellationToken)));

    public Task<IReadOnlyList<SiigoInvoiceDto>> ConfirmAnnulmentAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        Translating(async () => Map(await dispatcher.SendAsync(new ConfirmInvoiceAnnulmentCommand(tenantId, orderId), cancellationToken)));

    public Task<SiigoInvoicePdfDto> GetPdfAsync(Guid tenantId, Guid orderId, Guid invoiceId, CancellationToken cancellationToken) =>
        Translating(async () =>
        {
            var pdf = await dispatcher.QueryAsync(
                new GetInvoicePdfQuery(tenantId, orderId, invoiceId, FallbackName: "factura-siigo"), cancellationToken);
            return new SiigoInvoicePdfDto(pdf.Content, pdf.FileName);
        });

    public async Task SendWhatsAppAsync(Guid tenantId, Guid orderId, Guid invoiceId, CancellationToken cancellationToken) =>
        await Translating(() => dispatcher.SendAsync(new SendInvoiceWhatsAppCommand(tenantId, orderId, invoiceId), cancellationToken));

    public Task<SiigoInvoiceBatchDto> CreateBatchAsync(
        Guid tenantId, IReadOnlyList<Guid> orderIds, IReadOnlyList<SiigoPaymentChoice>? payments, CancellationToken cancellationToken) =>
        Translating(async () => Map(await dispatcher.SendAsync(
            new CreateInvoiceBatchCommand(
                tenantId,
                orderIds,
                payments is null
                    ? null
                    : [.. payments.Select(choice => new InvoicePaymentInput(choice.Kind, choice.ProofId, choice.SiigoPaymentTypeId))]),
            cancellationToken)));

    public Task<SiigoInvoiceBatchDto> GetBatchAsync(Guid tenantId, Guid batchId, CancellationToken cancellationToken) =>
        Translating(async () => Map(await dispatcher.QueryAsync(new GetInvoiceBatchQuery(tenantId, batchId), cancellationToken)));

    public Task<SiigoInvoiceBatchPageDto> ListBatchesAsync(
        Guid tenantId, string? page, string? pageSize, CancellationToken cancellationToken) =>
        Translating(async () =>
        {
            var result = await dispatcher.QueryAsync(new ListInvoiceBatchesQuery(tenantId, page, pageSize), cancellationToken);
            return new SiigoInvoiceBatchPageDto(
                [.. result.Items.Select(item => new SiigoInvoiceBatchSummaryDto(
                    item.Id, item.Status, item.Total, Map(item.StatusCounts), item.CreatedAt, item.FinishedAt))],
                result.Total,
                result.Page,
                result.PageSize);
        });

    public Task<Guid?> FindQueuedBatchIdAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        batches.FindOpenBatchIdAsync(tenantId, orderId, cancellationToken);

    public Task<SiigoCallFailurePageDto> ListCallFailuresAsync(
        Guid tenantId,
        string? operation,
        string? status,
        string? since,
        string? until,
        string? page,
        string? pageSize,
        CancellationToken cancellationToken) =>
        Translating(async () =>
        {
            var result = await dispatcher.QueryAsync(
                new ListInvoicingCallFailuresQuery(
                    tenantId, IntegrationProviders.Siigo.Key, operation, status, since, until, page, pageSize),
                cancellationToken);
            return new SiigoCallFailurePageDto(
                [.. result.Items.Select(item => new SiigoCallFailureSummaryDto(
                    item.Id, item.OccurredAt, item.Operation, item.Method, item.Path, item.Status, item.Reason, item.IdempotencyKey,
                    item.ProviderInvoiceId, item.TraceId))],
                result.Total,
                result.Page,
                result.PageSize);
        });

    public Task<SiigoCallFailureDetailDto> GetCallFailureAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        Translating(async () =>
        {
            var failure = await dispatcher.QueryAsync(
                new GetInvoicingCallFailureQuery(tenantId, id, IntegrationProviders.Siigo.Key), cancellationToken);
            return new SiigoCallFailureDetailDto(
                failure.Id, failure.OccurredAt, failure.Operation, failure.Method, failure.Path, failure.Status, failure.Reason,
                failure.IdempotencyKey, failure.ProviderInvoiceId, failure.TraceId, failure.RequestCurl, failure.ResponseBody);
        });

    /// <summary>La excepción gemela de Siigo de una de Facturación electrónica, o <c>null</c> si no lo es (sube tal cual). La traducción
    /// sola, para probarla sin base.</summary>
    internal static Exception? Translate(Exception exception) => exception switch
    {
        InvoiceNotReadyException notReady => new SiigoInvoiceNotReadyException(
            [.. notReady.Missing.Select(missing => new SiigoMissing(missing.Code, missing.Reference, missing.Label))]),
        InvoiceTotalsMismatchException mismatch => new SiigoInvoiceTotalsMismatchException(mismatch.QepTotal, mismatch.ComputedTotal),
        InvoiceResolveTooEarlyException tooEarly => new SiigoResolveTooEarlyException(tooEarly.AvailableAt),
        InvoiceAnnulmentRejectedException rejected => new SiigoAnnulmentRejectedException(
            SiigoLegacyCodes.ToSiigo(rejected.Code), rejected.Kind.ToString(), rejected.Number),
        InvoiceBatchOrderInProgressException inProgress => new SiigoInvoiceBatchOrderInProgressException(inProgress.OrderIds),
        DomainException domain and IHasFieldErrors fields when IsInvoicing(domain.Code) && fields.FieldErrors.Count > 0 =>
            new TranslatedFieldDomainException(SiigoLegacyCodes.ToSiigo(domain.Code), domain.Message, fields.FieldErrors),
        DomainException domain when IsInvoicing(domain.Code) =>
            new SiigoDomainException(SiigoLegacyCodes.ToSiigo(domain.Code), domain.Message),
        ResourceNotFoundException notFound when IsInvoicing(notFound.Code) =>
            new ResourceNotFoundException(SiigoLegacyCodes.ToSiigo(notFound.Code), notFound.Message),
        ResourceConflictException conflict when IsInvoicing(conflict.Code) =>
            new ResourceConflictException(SiigoLegacyCodes.ToSiigo(conflict.Code), conflict.Message, conflict),
        ServiceUnavailableException unavailable when IsInvoicing(unavailable.Code) =>
            new ServiceUnavailableException(SiigoLegacyCodes.ToSiigo(unavailable.Code), unavailable.Message),
        UpstreamServiceException upstream when IsInvoicing(upstream.Code) =>
            new UpstreamServiceException(SiigoLegacyCodes.ToSiigo(upstream.Code), upstream.Message),
        _ => null,
    };

    private static bool IsInvoicing(string code) => code.StartsWith(InvoicingPrefix, StringComparison.Ordinal);

    private static async Task<T> Translating<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (Exception exception) when (Translate(exception) is { } translated)
        {
            throw translated;
        }
    }

    private static IReadOnlyList<SiigoInvoiceDto> Map(IReadOnlyList<InvoiceDto> rows) => [.. rows.Select(Map)];

    private static SiigoInvoiceDto Map(InvoiceDto row) => new(
        row.Id,
        row.Kind,
        row.Status,
        row.Number,
        row.Cufe,
        row.ProviderTotal,
        SiigoLegacyCodes.ToSiigoOrNull(row.ErrorCode),
        row.ErrorDetail,
        row.ExpectedPaymentsTotal,
        row.OrderChanged,
        row.Attempts,
        row.CreatedAt,
        row.UpdatedAt,
        row.OrderMarkFailed,
        row.HasPdf,
        row.CanSendWhatsApp,
        row.AwaitingConfirmation,
        row.CanResend,
        row.CanResolve,
        row.MissingAvailableAt,
        row.CanResolveMissing,
        row.CanConfirmAnnulment,
        row.OrderUnmarkFailed);

    private static IReadOnlyList<SiigoInvoiceBatchStatusCountDto> Map(IReadOnlyList<InvoiceBatchStatusCountDto> counts) =>
        [.. counts.Select(count => new SiigoInvoiceBatchStatusCountDto(count.Status, count.Count))];

    private static SiigoInvoiceBatchDto Map(InvoiceBatchDto batch) => new(
        batch.Id,
        batch.Status,
        batch.Total,
        batch.Invoiced,
        batch.Skipped,
        batch.Failed,
        batch.CreatedAt,
        batch.FinishedAt,
        [
            .. batch.Items.Select(item => new SiigoInvoiceBatchItemDto(
                item.OrderId,
                item.Position,
                item.OrderNumber,
                item.CustomerName,
                item.Status,
                SiigoLegacyCodes.ToSiigoOrNull(item.ErrorCode),
                item.ProviderErrors,
                item.InvoiceId,
                item.InvoiceNumber,
                item.Missing,
                item.OrderMarkFailed,
                item.CanResend,
                item.CanResolve,
                item.MissingAvailableAt,
                item.CanResolveMissing)),
        ],
        Map(batch.StatusCounts));

    // Un 422 con el mapa de campos, con el código ya traducido: SiigoDomainException no lleva campos.
    private sealed class TranslatedFieldDomainException(
        string code, string message, IReadOnlyDictionary<string, string[]> fieldErrors)
        : DomainException(code, message), IHasFieldErrors
    {
        public IReadOnlyDictionary<string, string[]> FieldErrors { get; } = fieldErrors;
    }
}
