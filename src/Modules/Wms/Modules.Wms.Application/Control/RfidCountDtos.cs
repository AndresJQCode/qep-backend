namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>POST …/rfid-counts/preview</c>. No escribe, así que no lleva <c>Idempotency-Key</c>. <c>[]</c> vale («no se
/// leyó nada»); ausente no, para que un cuerpo mal armado no se lea como una estantería vacía.</summary>
public sealed record PreviewRfidCountRequest(Guid LocationId, IReadOnlyList<string>? Epcs);

/// <summary>Cuerpo de <c>POST …/rfid-counts</c>. Ruta IK. Un <c>locationId</c> ausente llega como <see cref="Guid.Empty"/>, que no
/// existe.</summary>
public sealed record SubmitRfidCountRequest(
    Guid LocationId,
    IReadOnlyList<string>? Epcs,
    IReadOnlyList<RfidCountQuantityRequest?>? Quantities,
    DateTimeOffset? OccurredAt,
    string? DeviceId) : IIdempotentRequest;

/// <summary>Una cantidad escrita a mano, que reemplaza a lo leído de esa variante. <c>Quantity</c> es nulable para que la ausente no
/// llegue como 0 y proponga dar de baja todo.</summary>
public sealed record RfidCountQuantityRequest(Guid VariantId, decimal? Quantity);

/// <summary>Lo que un conteo dice de un producto antes de enviarlo. <b>No lleva lo esperado ni la diferencia</b>: el conteo es a
/// ciegas, sólo se sabe si cuadra.</summary>
public sealed record RfidCountPreviewItemDto(
    Guid VariantId, string ProductName, string VariantName, string Code, int TagsRead, string Status);

public sealed record RfidCountPreviewDto(IReadOnlyList<RfidCountPreviewItemDto> Items, int UnknownTags);

/// <summary>Como <see cref="RfidCountPreviewItemDto"/>, con el número del ajuste propuesto o reutilizado; nulo si no hay. Nunca dice
/// por qué no se propuso.</summary>
public sealed record RfidCountItemDto(
    Guid VariantId,
    string ProductName,
    string VariantName,
    string Code,
    int TagsRead,
    string Status,
    string? AdjustmentNumber);

public sealed record RfidCountDto(IReadOnlyList<RfidCountItemDto> Items, int UnknownTags);
