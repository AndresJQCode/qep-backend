using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inbound;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>close</c>: la versión del documento que el supervisor leyó y si acepta cerrar con faltantes (decisión del
/// owner, 2026-11-28).</summary>
public sealed record CloseInboundDocumentRequest(long Version, bool AcceptShortfall) : IVersionedRequest;

public sealed record CloseInboundDocumentCommand(Guid TenantId, Guid DocumentId, long Version, bool AcceptShortfall) : ICommand<InboundDocumentDto>;

/// <summary>
/// Cierra el documento de entrada y avisa a Compras (spec T3a §6.7, §12 B3, Q1, Q3). Ruta SK (<c>inbound:{id}:close:{version}</c>) con
/// <c>wms.discrepancy.resolve</c>: cerrar con faltantes es decisión del supervisor. Orden: documento (<c>TryLockDocumentAsync</c>) →
/// versión → documento abierto → sin recepción en conteo → sin <c>LotMissing</c> ni <c>LateCount</c> abiertas → la orden por el puerto.
/// Con la orden <c>Cancelled</c> cierra sin más revisiones, sin <c>ShortReceipt</c> y sin faltante.
/// </summary>
public sealed class CloseInboundDocumentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts operationReceipts,
    IWmsAuditRecorder auditRecorder,
    IWmsEventPublisher events,
    IClock clock,
    IInboundDocumentRepository documents,
    IReceiptRepository receipts,
    IIncidentRepository incidentRepository,
    IWmsPurchaseOrderReader orders,
    ReceivingIncidents incidents,
    InboundDocumentComposer composer)
    : ICommandHandler<CloseInboundDocumentCommand, InboundDocumentDto>
{
    private static readonly IncidentType[] BlockingTypes = [IncidentType.LotMissing, IncidentType.LateCount];

    public async Task<InboundDocumentDto> HandleAsync(CloseInboundDocumentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.DiscrepancyResolve, ct: cancellationToken);
        await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!await unitOfWork.TryLockDocumentAsync(command.DocumentId, cancellationToken))
        {
            throw new ResourceConflictException(
                WmsErrorCodes.DocumentBusy, "Este documento se está procesando en este momento. Intenta de nuevo en unos segundos.");
        }

        var document = await documents.GetAsync(command.TenantId, command.DocumentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(command.DocumentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.DiscrepancyResolve, document.OwnerId, document.WarehouseId, cancellationToken);
        WmsVersions.Ensure(document.Version, command.Version);
        document.EnsureOpen();

        if (await receipts.FindCountingAsync(command.TenantId, document.Id, cancellationToken) is not null)
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundReceiptInProgress, "Hay una recepción en conteo: confírmala o descártala antes de cerrar el documento.");
        }

        if (await incidentRepository.CountOpenByInboundAsync(command.TenantId, document.Id, BlockingTypes, cancellationToken) > 0)
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundPendingIncidents, "Hay lotes por completar o conteos tardíos sin resolver: resuélvelos antes de cerrar.");
        }

        var now = clock.UtcNow;
        var order = await orders.GetAsync(command.TenantId, document.SourceId, cancellationToken);
        var cancelled = order is { Status: WmsPurchaseOrderStatus.Cancelled };
        var shortfalls = cancelled ? [] : document.Shortfalls();
        if (!cancelled)
        {
            if (document.NothingArrived)
            {
                throw new WmsDomainException(
                    WmsErrorCodes.InboundNothingReceived, "No se recibió nada de esta orden: cancélala en Compras en vez de cerrarla.");
            }

            if (shortfalls.Count > 0 && !command.AcceptShortfall)
            {
                throw new ShortfallNotAcknowledgedException(shortfalls);
            }

            foreach (var shortfall in shortfalls)
            {
                await incidents.ReportResolvedAsync(
                    document,
                    IncidentType.ShortReceipt,
                    new IncidentSubject(
                        null, null, null, shortfall.VariantId, null, null, shortfall.ExpectedQty, shortfall.ArrivedQty,
                        InboundSourceLineId: shortfall.SourceLineId),
                    $"Faltaron {shortfall.ShortfallQty:0.######}",
                    IncidentResolution.Accept,
                    "El supervisor cerró el documento aceptando el faltante.",
                    now,
                    cancellationToken);
            }
        }

        document.Close(member, now);
        events.PublishInboundClosed(
            new InboundClosedEvent(
                document.TenantId,
                document.Id,
                document.SourceId,
                document.WarehouseId,
                now,
                member,
                shortfalls.Count > 0,
                [.. document.Lines
                    .OrderBy(line => line.Position)
                    .Select(line => new InboundClosedLine(line.SourceLineId, line.ExpectedQty, line.ReceivedQty, line.DamagedQty))]),
            now);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            InboundClosed,
            Resources.InboundDocument,
            document.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["sourceNumber"] = document.SourceNumber,
                ["closedWithShortfall"] = (shortfalls.Count > 0).ToString(),
                ["orderCancelled"] = cancelled.ToString(),
            },
            now);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(document, cancellationToken);
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }
}
