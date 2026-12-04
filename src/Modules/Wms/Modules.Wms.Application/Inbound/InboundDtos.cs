namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>POST /inbound-documents</c>. Ruta IK. <c>SourceType</c> viaja para que otros orígenes entren después; hoy sólo
/// <c>PurchaseOrder</c>.</summary>
public sealed record OpenInboundDocumentRequest(string? SourceType, Guid SourceId, Guid WarehouseId) : IIdempotentRequest;

/// <summary>Una orden que se puede recibir. <c>OpenDocumentId</c> existe para que la pantalla ofrezca «continuar» en vez de «abrir»
/// sin otra llamada (BFF).</summary>
public sealed record ReceivableOrderDto(
    Guid Id, string Number, string SupplierName, DateTimeOffset ConfirmedAt, int LineCount, Guid? OpenDocumentId);

/// <summary>La página de órdenes por recibir. <c>ReceivingEnabled</c> va en la envoltura y no por fila (BFF): con la recepción apagada la
/// lista sale vacía, y sin el indicador la pantalla de quien recibe (<c>wms.receipt.perform</c>, que no puede leer <c>GET /settings</c>)
/// no distingue «recepción apagada» de «no hay órdenes». Es la compuerta efectiva: el ajuste de <c>wms.settings</c> y el módulo
/// <c>wms</c> del tenant.</summary>
public sealed record ReceivableOrderPageDto(
    IReadOnlyList<ReceivableOrderDto> Items, int Page, int PageSize, int TotalCount, bool ReceivingEnabled);

/// <summary>
/// Una línea del documento, completa aunque esté en cero (BFF: un elemento que desaparece obliga a la pantalla a conocer las reglas
/// del backend para dibujar el que falta). <c>CountingQty</c> es lo contado en la recepción en curso, que no mueve cantidades del
/// documento (spec T3a §10b.12); <c>ShortfallQty</c> ya viene calculada (lo dañado cuenta como llegado, §12 Q1) para que la pantalla
/// no repita la regla. <c>Barcodes</c>, <c>Tracking</c>, <c>TracksExpiry</c>, <c>BaseUom</c> y <c>BaseUomPrecision</c> son lo que la
/// app del operario necesita para validar un escaneo sin consultar el perfil (§12 I11); son nulos o vacíos en una línea sin variante.
/// </summary>
public sealed record InboundLineDto(
    Guid SourceLineId,
    Guid? VariantId,
    string Code,
    string Name,
    int Position,
    decimal ExpectedQty,
    decimal ReceivedQty,
    decimal QuarantinedQty,
    decimal DamagedQty,
    decimal CountingQty,
    decimal ShortfallQty,
    IReadOnlyList<string> Barcodes,
    string? Tracking,
    bool TracksExpiry,
    string? BaseUom,
    int? BaseUomPrecision);

/// <summary>La fila de cada recepción del documento: lo justo para que la pantalla pinte el historial y sepa cuál está en conteo.
/// <c>Version</c> es la que <c>confirm</c> y <c>discard</c> mandan. <c>StartedByName</c> y <c>ConfirmedByName</c> se resuelven en el servidor,
/// en lote (BFF: la pantalla pinta «quién contó» en cada fila sin un viaje por recepción); son nulos si la persona no tiene nombre y
/// <c>ConfirmedByName</c> también mientras la recepción no se confirma. <c>HandlingUnitCount</c> (T3b §7, BFF) son las cajas y palets que
/// se abrieron en la recepción, en cualquier estado: la consola lo muestra sin abrir la recepción.</summary>
public sealed record ReceiptSummaryDto(
    Guid Id,
    string Status,
    Guid StartedBy,
    DateTimeOffset StartedAt,
    Guid? ConfirmedBy,
    DateTimeOffset? ConfirmedAt,
    long Version,
    string? StartedByName,
    string? ConfirmedByName,
    int HandlingUnitCount);

/// <summary>La ficha del documento de entrada, todo lo que la pantalla de recepción dibuja en una llamada. <c>CountingReceiptId</c> es
/// la recepción en conteo, si hay una: la pantalla no la busca en <c>Receipts</c>. <c>Version</c> es la que <c>close</c> manda y sube
/// con cada confirmación o resolución que cambia cantidades. <c>PendingIncidentCount</c> son las novedades abiertas que hoy impiden
/// cerrar (<c>wms.inbound.pending_incidents</c>: <c>LotMissing</c> y <c>LateCount</c> en <c>Open</c> o <c>InReview</c>), calculadas con la
/// misma regla que <c>close</c> (BFF: la pantalla decide si ofrece «Cerrar» sin traer la bandeja de novedades).</summary>
public sealed record InboundDocumentDto(
    Guid Id,
    string SourceType,
    Guid SourceId,
    string SourceNumber,
    string SupplierName,
    Guid WarehouseId,
    string Status,
    Guid OpenedBy,
    DateTimeOffset OpenedAt,
    Guid? ClosedBy,
    DateTimeOffset? ClosedAt,
    long Version,
    Guid? CountingReceiptId,
    IReadOnlyList<InboundLineDto> Lines,
    IReadOnlyList<ReceiptSummaryDto> Receipts,
    int PendingIncidentCount);

/// <summary>La fila de la lista de documentos; <c>LineCount</c> evita cargar las líneas para pintar la fila.</summary>
public sealed record InboundDocumentSummaryDto(
    Guid Id, string SourceNumber, string SupplierName, Guid WarehouseId, string Status, DateTimeOffset OpenedAt, int LineCount, long Version);

public sealed record InboundDocumentPageDto(IReadOnlyList<InboundDocumentSummaryDto> Items, int Page, int PageSize, int TotalCount);
