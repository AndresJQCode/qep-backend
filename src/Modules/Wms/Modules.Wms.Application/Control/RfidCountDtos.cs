using System.Text.Json.Serialization;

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
    string? DeviceId,
    // Ausente cuando no viene, para que el hash de un envío sin «placements» sea el de antes del campo.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<RfidCountPlacementRequest?>? Placements = null) : IIdempotentRequest;

/// <summary>Dónde está un producto que se leyó y que el sistema no esperaba en la estantería: <c>LocationId</c> es un slot
/// (<c>Bin</c>) de ella. No lleva cantidad: es la contada.</summary>
public sealed record RfidCountPlacementRequest(Guid VariantId, Guid LocationId);

/// <summary>Una cantidad escrita a mano, que reemplaza a lo leído de esa variante. <c>Quantity</c> es nulable para que la ausente no
/// llegue como 0 y proponga dar de baja todo.</summary>
public sealed record RfidCountQuantityRequest(Guid VariantId, decimal? Quantity);

/// <summary>Lo que un conteo dice de un producto antes de enviarlo. <b>No lleva lo esperado ni la diferencia</b>: el conteo es a
/// ciegas, sólo se sabe si cuadra.</summary>
public sealed record RfidCountPreviewItemDto(
    Guid VariantId, string ProductName, string VariantName, string Code, int TagsRead, string Status);

public sealed record RfidCountPreviewDto(IReadOnlyList<RfidCountPreviewItemDto> Items, int UnknownTags);

/// <summary>Como <see cref="RfidCountPreviewItemDto"/>, con el número del ajuste propuesto o reutilizado; nulo si no hay. Nunca dice
/// por qué no se propuso. <c>TaskNumbers</c> son los <c>Count</c> creados o ya abiertos para contar el producto slot por slot, sin
/// repetir y en orden de número; nunca es nulo, y no viene lleno a la vez que <c>AdjustmentNumber</c>.</summary>
public sealed record RfidCountItemDto(
    Guid VariantId,
    string ProductName,
    string VariantName,
    string Code,
    int TagsRead,
    string Status,
    string? AdjustmentNumber,
    IReadOnlyList<string> TaskNumbers);

public sealed record RfidCountDto(IReadOnlyList<RfidCountItemDto> Items, int UnknownTags);

/// <summary>El mapeo es campo a campo a propósito: <c>ExpectedQty</c> y la clave ajustable de <c>RfidCountResult</c> no salen.</summary>
internal static class RfidCountDtoMapper
{
    public static RfidCountPreviewDto ToPreview(RfidCountReading reading) =>
        new(
            [
                .. reading.Products.Select(product => new RfidCountPreviewItemDto(
                    product.Variant.VariantId,
                    product.Variant.ProductName,
                    product.Variant.VariantName,
                    product.Variant.Code,
                    product.Result.TagsRead,
                    product.Result.Status.ToString())),
            ],
            reading.UnknownTags);

    /// <param name="adjustmentNumbers">Por variante, el número del ajuste propuesto o reutilizado.</param>
    /// <param name="taskNumbers">Por variante, los números de sus <c>Count</c>.</param>
    public static RfidCountDto ToDto(
        RfidCountReading reading,
        IReadOnlyDictionary<Guid, string> adjustmentNumbers,
        ILookup<Guid, string> taskNumbers) =>
        new(
            [
                .. reading.Products.Select(product => new RfidCountItemDto(
                    product.Variant.VariantId,
                    product.Variant.ProductName,
                    product.Variant.VariantName,
                    product.Variant.Code,
                    product.Result.TagsRead,
                    product.Result.Status.ToString(),
                    adjustmentNumbers.GetValueOrDefault(product.Variant.VariantId),
                    [.. taskNumbers[product.Variant.VariantId].Distinct().Order(StringComparer.Ordinal)])),
            ],
            reading.UnknownTags);
}
