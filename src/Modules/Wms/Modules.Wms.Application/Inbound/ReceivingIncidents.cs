using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Arma las novedades de recepción (spec T3a §5.4): las numera (<c>NOV-…</c>, con el lock <c>incident-seq</c>, después de los
/// de la recepción y del documento), las ata al documento y a la recepción, y les pone el muelle de la bodega como ubicación y el dueño
/// del documento. No guarda: comparte la transacción del handler.</summary>
public sealed class ReceivingIncidents(
    IIncidentRepository incidents,
    IWarehouseRepository warehouses,
    IWmsUnitOfWork unitOfWork,
    WmsNumberingDay numberingDay)
{
    private readonly Dictionary<Guid, LocationId?> _docks = [];

    public async Task<Incident> ReportAsync(
        InboundDocument document,
        Guid? receiptId,
        IncidentType type,
        IncidentSubject subject,
        string? note,
        string? rawPayload,
        IReadOnlyList<IncidentEvidence> evidence,
        Guid reportedBy,
        string? deviceId,
        string? operationKey,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        string? rawCode = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(subject);

        var number = await incidents.NextNumberAsync(
            document.TenantId, await numberingDay.OfAsync(document.TenantId, now, cancellationToken), cancellationToken);
        var incident = Incident.Report(
            document.TenantId,
            number,
            new WarehouseId(document.WarehouseId),
            new OwnerId(document.OwnerId),
            type,
            subject with { Location = await DockOfAsync(document, cancellationToken), InboundDocumentId = document.Id, ReceiptId = receiptId },
            note,
            rawCode,
            rawPayload,
            evidence,
            reportedBy,
            deviceId,
            operationKey,
            now,
            now);
        incidents.Add(incident);
        // La numeración es count + 1 bajo el candado advisory de incident-seq (NextNumberAsync): sin enviar ésta, la siguiente novedad de la
        // misma transacción contaría una menos y repetiría el número.
        await unitOfWork.FlushAsync(cancellationToken);
        return incident;
    }

    /// <summary>Una novedad informativa que nace <b>resuelta</b> por el sistema (la <c>ShortReceipt</c> de cerrar el documento): se numera
    /// igual y se ata al documento; no lleva recepción.</summary>
    public async Task<Incident> ReportResolvedAsync(
        InboundDocument document,
        IncidentType type,
        IncidentSubject subject,
        string? note,
        IncidentResolution resolution,
        string resolutionNote,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(subject);

        var number = await incidents.NextNumberAsync(
            document.TenantId, await numberingDay.OfAsync(document.TenantId, now, cancellationToken), cancellationToken);
        var incident = Incident.ReportResolved(
            document.TenantId,
            number,
            new WarehouseId(document.WarehouseId),
            new OwnerId(document.OwnerId),
            type,
            subject with { Location = await DockOfAsync(document, cancellationToken), InboundDocumentId = document.Id },
            note,
            resolution,
            resolutionNote,
            now);
        incidents.Add(incident);
        // La numeración sale del máximo guardado: sin enviar ésta, la siguiente novedad de la misma transacción repetiría el número.
        await unitOfWork.FlushAsync(cancellationToken);
        return incident;
    }

    /// <summary>El muelle de recepción de la bodega del documento, o <c>null</c> si no tiene.</summary>
    public async Task<LocationId?> DockOfAsync(InboundDocument document, CancellationToken cancellationToken)
    {
        if (!_docks.TryGetValue(document.WarehouseId, out var dock))
        {
            var warehouse = await warehouses.GetAsync(document.TenantId, new WarehouseId(document.WarehouseId), cancellationToken);
            dock = warehouse?.ReceivingDockId;
            _docks[document.WarehouseId] = dock;
        }

        return dock;
    }
}
