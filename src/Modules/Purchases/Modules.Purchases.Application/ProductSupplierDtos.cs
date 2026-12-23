namespace Modules.Purchases.Application;

/// <summary>
/// Los proveedores de un producto como la pantalla «Proveedores» de la ficha los dibuja (tarjeta 615): una fila por vínculo con una
/// variante del producto, mayorista o externo.
/// </summary>
/// <remarks>BFF: <c>PUT</c> y <c>preferred</c> devuelven <b>toda la lista del producto</b> y no sólo la fila: marcar un preferido
/// cambia también la <c>version</c> del anterior, y con una sola fila la pantalla guardaría una versión vieja y recibiría 412 en el
/// siguiente clic. Las filas vienen por posición de la variante, el preferido primero y luego por nombre del proveedor.</remarks>
public sealed record ProductSuppliersDto(IReadOnlyList<ProductSupplierDto> Items);

/// <summary>El proveedor de una fila: <c>IsLinked</c> es un mayorista de QEP vinculado, <c>IsActive</c> el estado de su ficha.</summary>
public sealed record ProductSupplierRefDto(Guid Id, string Name, bool IsLinked, bool IsActive);

/// <summary>
/// Una fila de «Proveedores del producto». <c>Id</c> es el del vínculo (<c>PUT</c>, <c>preferred</c> y <c>DELETE</c> van por él).
/// </summary>
/// <remarks>BFF: <c>VariantName</c> son los valores de opción de la variante (<c>M / Azul</c>) y viaja <c>null</c> si el producto no
/// tiene opciones: la pantalla sólo agrupa por variante cuando hay más de una. <c>UnitCost</c> es sin IVA y <c>Currency</c> su moneda:
/// con un mayorista vinculado salen de su lista vigente y viajan <c>null</c> los dos si el mayorista ocultó los precios, si la
/// relación no está activa o si el producto ya no es visible para el comprador (la lectura nunca falla por eso); con un proveedor
/// externo, o con un mayorista que se desvinculó, son los guardados. <c>ReceivedQuantity</c> y <c>LastPurchasedAt</c> son del
/// <b>proveedor</b> y de la variante, no del vínculo: si dos productos del mismo mayorista apuntan a la misma variante propia las dos
/// filas repiten el número, y la pantalla no debe sumarlas. <c>LastPurchasedAt</c> es la fecha de confirmación más reciente (no la de
/// recepción) y viaja <c>null</c> si nunca se le compró. <c>Version</c> es la del vínculo, la que va en <c>If-Match</c>.</remarks>
public sealed record ProductSupplierDto(
    Guid Id,
    Guid VariantId,
    string? VariantName,
    ProductSupplierRefDto Supplier,
    string? SupplierCode,
    decimal? UnitCost,
    string? Currency,
    bool IsPreferred,
    decimal ReceivedQuantity,
    DateTimeOffset? LastPurchasedAt,
    long Version);

/// <summary>
/// El cuerpo de <c>PUT /supplier-products/{id}</c>: el recurso editable completo (<c>supplierCode</c> ausente o vacío queda nulo). Con
/// costo de lista (un mayorista vinculado) <c>UnitCost</c> y <c>Currency</c> van ausentes o nulos; con costo guardado van los dos.
/// </summary>
public sealed record UpdateSupplierProductRequest(string? SupplierCode, decimal? UnitCost, string? Currency);
