namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>POST /inbound-documents</c>. Ruta IK. <c>SourceType</c> viaja para que otros orígenes entren después; hoy sólo
/// <c>PurchaseOrder</c>.</summary>
public sealed record OpenInboundDocumentRequest(string? SourceType, Guid SourceId, Guid WarehouseId) : IIdempotentRequest;

/// <summary>Una orden que se puede recibir. <c>OpenDocumentId</c> existe para que la pantalla ofrezca «continuar» en vez de «abrir»
/// sin otra llamada (BFF).</summary>
public sealed record ReceivableOrderDto(
    Guid Id, string Number, string SupplierName, DateTimeOffset ConfirmedAt, int LineCount, Guid? OpenDocumentId);

public sealed record ReceivableOrderPageDto(IReadOnlyList<ReceivableOrderDto> Items, int Page, int PageSize, int TotalCount);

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
/// <c>Version</c> es la que <c>confirm</c> y <c>discard</c> mandan.</summary>
public sealed record ReceiptSummaryDto(
    Guid Id, string Status, Guid StartedBy, DateTimeOffset StartedAt, Guid? ConfirmedBy, DateTimeOffset? ConfirmedAt, long Version);

/// <summary>La ficha del documento de entrada, todo lo que la pantalla de recepción dibuja en una llamada. <c>CountingReceiptId</c> es
/// la recepción en conteo, si hay una: la pantalla no la busca en <c>Receipts</c>. <c>Version</c> es la que <c>close</c> manda y sube
/// con cada confirmación o resolución que cambia cantidades.</summary>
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
    IReadOnlyList<ReceiptSummaryDto> Receipts);

/// <summary>La fila de la lista de documentos; <c>LineCount</c> evita cargar las líneas para pintar la fila.</summary>
public sealed record InboundDocumentSummaryDto(
    Guid Id, string SourceNumber, string SupplierName, Guid WarehouseId, string Status, DateTimeOffset OpenedAt, int LineCount, long Version);

public sealed record InboundDocumentPageDto(IReadOnlyList<InboundDocumentSummaryDto> Items, int Page, int PageSize, int TotalCount);
