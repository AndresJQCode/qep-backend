namespace Modules.Purchases.Application;

/// <summary>
/// Quién vende un producto propio y a qué costo (tarjeta 617), para comparar proveedores al armar una orden. Una oferta por proveedor.
/// </summary>
/// <remarks>BFF: <c>Items</c> viene ya en el orden en que la pantalla los pinta (el preferido primero, luego por costo ascendente en la
/// moneda del tenant, luego los de otra moneda y al final los sin precio), así que la pantalla no ordena ni compara montos: comparar
/// montos de monedas distintas sería inventar una conversión que el sistema no hace. <c>Items</c> viaja siempre y vacío si nadie
/// vende el producto (200, no 404).</remarks>
public sealed record VariantOffersDto(VariantOfferProductDto Product, IReadOnlyList<VariantOfferDto> Items);

/// <summary>
/// El producto que se compara. <c>Stock</c> es el existente propio sumado entre bodegas y viaja <c>null</c> sin <c>wms.stock.read</c>,
/// con el módulo de inventario apagado o si el producto no maneja inventario; con inventario y sin saldo es 0 (la pantalla distingue
/// «no sé» de «cero»).
/// </summary>
public sealed record VariantOfferProductDto(Guid VariantId, string Code, string Name, decimal? Stock);

/// <summary>
/// La oferta de un proveedor. <c>UnitCost</c> es sin IVA, también el de un mayorista (sale de su lista, sin el impuesto), y
/// <c>Currency</c> su moneda: viajan <c>null</c> los dos si el mayorista ocultó sus precios o la relación no está activa (la lectura
/// nunca falla por eso) y el proveedor va al final. <c>IsPreferred</c> es del proveedor para este producto. <c>LastPurchasedAt</c> es
/// la confirmación más reciente de una orden a ese proveedor con este producto, o <c>null</c> si nunca se le compró.
/// </summary>
/// <remarks>BFF: no trae <c>isActive</c>: un proveedor inactivo aparece igual y el 422 <c>purchases.order.supplier_inactive</c> de
/// <c>draft-lines</c> es el que lo dice al elegirlo.</remarks>
public sealed record VariantOfferDto(
    VariantOfferSupplierDto Supplier,
    string? SupplierCode,
    decimal? UnitCost,
    string? Currency,
    bool IsPreferred,
    DateTimeOffset? LastPurchasedAt);

/// <summary><c>IsLinked</c> es un mayorista de QEP vinculado: su producto se pide por su catálogo.</summary>
public sealed record VariantOfferSupplierDto(Guid Id, string Name, bool IsLinked);
