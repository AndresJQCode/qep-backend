using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>POST /rfid-tags/lookup</c>. No escribe, así que no lleva <c>Idempotency-Key</c>.</summary>
public sealed record LookupRfidTagsRequest(IReadOnlyList<string>? Epcs);

/// <summary>Cuerpo de <c>POST /rfid-tags</c>. Ruta IK. Un <c>variantId</c> ausente llega como <see cref="Guid.Empty"/>, que Catalog
/// no conoce.</summary>
public sealed record AssignRfidTagsRequest(Guid VariantId, IReadOnlyList<string>? Epcs, bool Reassign = false) : IIdempotentRequest;

/// <summary>Una etiqueta RFID con el producto al que está asociada: la app la dibuja sin preguntar otra vez al catálogo.</summary>
public sealed record RfidTagDto(string Epc, Guid VariantId, string ProductName, string VariantName, string Code);

/// <summary>Sólo las conocidas, en el orden en que se pidieron.</summary>
public sealed record RfidTagLookupDto(IReadOnlyList<RfidTagDto> Items);

/// <summary><c>Assigned + Unchanged + Conflicts.Count</c> es la cantidad de EPC distintos; <c>Assigned</c> incluye las reasignadas.
/// Cada conflicto trae la variante que la etiqueta tiene hoy, para que la pantalla pregunte si la cambia.</summary>
public sealed record RfidTagAssignmentDto(int Assigned, int Unchanged, IReadOnlyList<RfidTagDto> Conflicts);

internal static class RfidTagDtoMapper
{
    public static RfidTagDto ToDto(RfidTag tag, WmsVariantSnapshot variant) =>
        new(tag.Epc, tag.VariantId, variant.ProductName, variant.VariantName, variant.Code);
}
