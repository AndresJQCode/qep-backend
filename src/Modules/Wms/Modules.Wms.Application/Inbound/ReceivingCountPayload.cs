using System.Text.Json;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary>
/// Un conteo que no entró a <c>receipt_counts</c> y viaja en el <c>raw_payload</c> de una novedad: el de un <c>LateCount</c> (llegó con
/// la recepción ya cerrada) y el de un <c>LotMissing</c> cuando se completa el lote. Va en camelCase, como la acción rechazada de un
/// <c>SyncConflict</c>. <c>ToCounted</c> lo vuelve la entrada del reparto de <see cref="ReceiptAllocator"/>. <c>HandlingUnitId</c> (T3b §5.5)
/// es la placa del conteo; falta en los payloads anteriores a T3b, que se leen como suelto.
/// </summary>
public sealed record ReceivingCountPayload(
    Guid VariantId,
    Guid? SourceLineId,
    decimal Delta,
    string? LotCode,
    DateOnly? ExpiresOn,
    string Condition,
    bool LotUnknown,
    IReadOnlyList<Guid> PhotoFileIds,
    DateTimeOffset CountedAt,
    Guid CountedBy,
    Guid? HandlingUnitId = null,
    string? Serial = null)
{
    public ReceiptCondition ConditionValue => Enum.Parse<ReceiptCondition>(Condition);

    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public static ReceivingCountPayload? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var payload = JsonSerializer.Deserialize<ReceivingCountPayload>(json, JsonSerializerOptions.Web);
            return payload is not null && Enum.TryParse<ReceiptCondition>(payload.Condition, out _) ? payload : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public CountedQuantity ToCounted() =>
        new(null, CountedBy, new ReceiptCountKey(VariantId, SourceLineId, LotCode, ExpiresOn, ConditionValue, LotUnknown, HandlingUnitId), Delta, PhotoFileIds ?? [], Serial);
}

/// <summary>
/// Spec serie §6.1 (T3b §5.5): las series de una parte del reparto que abrió novedad (<c>OverReceipt</c>, <c>UnexpectedItem</c>,
/// <c>DamagedOnReceipt</c>), en su <c>raw_payload</c>. Resolverla mueve cada serie: el ledger exige la serie de cada unidad.
/// </summary>
public sealed record ReceivingSerialsPayload(IReadOnlyList<string> Serials)
{
    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    /// <summary>Las series del payload, o vacío si la novedad no las trae (una variante sin serie, o un payload de otra forma).</summary>
    public static IReadOnlyList<string> SerialsOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<ReceivingSerialsPayload>(json, JsonSerializerOptions.Web)?.Serials ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>A qué línea del documento cuenta un conteo (spec T3a, decisión 1 del plan): la que nombra, o, si no nombra ninguna, la
/// primera línea por posición con esa variante; sin línea, es «no esperado». Una línea con otra variante no se acepta.</summary>
public static class ReceivingLines
{
    /// <summary>La línea nombrada, o la primera de la variante, o <c>null</c> si la variante no está en la orden. Devuelve el motivo
    /// cuando la línea nombrada no existe o es de otra variante.</summary>
    public static (Guid? SourceLineId, string? Problem) Resolve(InboundDocument document, Guid variantId, Guid? sourceLineId)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (sourceLineId is { } named)
        {
            var line = document.Lines.SingleOrDefault(candidate => candidate.SourceLineId == named);
            if (line is null)
            {
                return (null, "The line does not belong to the document.");
            }

            return line.VariantId == variantId ? (named, null) : (null, "The line is of another variant.");
        }

        var first = document.Lines.Where(line => line.VariantId == variantId).OrderBy(line => line.Position).FirstOrDefault();
        return (first?.SourceLineId, null);
    }
}
