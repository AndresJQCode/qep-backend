namespace Modules.Purchases.Application;

/// <summary>
/// Los productos propios que una persona debe revisar (tarjeta 619): las compras anteriores los emparejaron sólo por código y pueden
/// haber cruzado inventario de dos productos distintos. Una página con su total.
/// </summary>
/// <remarks>BFF: <c>Total</c> cuenta todos los productos pendientes y no sólo los de la página, porque la pantalla pinta «N por
/// revisar» y la lista se pagina aquí: sumar páginas del lado del cliente daría un total que depende de la página que se mira. Los
/// <c>Items</c> viajan por nombre, código e id. Un producto resuelto sale de la lista: la pantalla vuelve a pedirla.</remarks>
public sealed record ProductReviewsResponse(IReadOnlyList<ProductReviewDto> Items, int Total, int Page, int PageSize);

/// <summary>
/// Un producto propio por revisar. <c>Stock</c> es el existente propio sumado entre bodegas y viaja <c>null</c> sin
/// <c>wms.stock.read</c>, con el módulo de inventario apagado o si el producto no maneja inventario; con inventario y sin saldo es 0.
/// </summary>
/// <remarks>BFF: <c>Sources</c> trae <b>todos</b> los orígenes pendientes del producto, también el que lo creó (va primero): la
/// pantalla de «Son distintos» necesita ver a cuál de ellos se queda el producto actual. Siempre viaja con al menos uno.</remarks>
public sealed record ProductReviewDto(
    Guid VariantId, string Code, string Name, decimal? Stock, IReadOnlyList<ProductReviewSourceDto> Sources);

/// <summary>
/// Un origen: el producto de un mayorista que llegó en líneas de órdenes a ese producto propio. <c>ReceivedQuantity</c> es lo que
/// entró de ese proveedor a ese producto (la regla de la ficha de proveedores del producto). <c>SupplierCode</c> y
/// <c>SupplierProductName</c> son los de su compra más reciente.
/// </summary>
/// <remarks>BFF: <c>SuggestedCode</c> es el código libre para crear un producto nuevo con este origen (el del proveedor si está
/// libre; si no, con sufijo <c>001-2</c>, <c>001-3</c>…) y no se repite entre los orígenes de la página: lo calcula el backend porque
/// el frontend no ve los códigos en uso, y así «Son distintos» llega con el campo ya lleno y sin choques entre sí.</remarks>
public sealed record ProductReviewSourceDto(
    Guid SupplierId,
    string SupplierName,
    Guid SupplierVariantId,
    string SupplierCode,
    string SupplierProductName,
    decimal ReceivedQuantity,
    string SuggestedCode);

/// <summary>
/// El cuerpo de <c>split</c> (tarjeta 619): qué orígenes del producto revisado dejan de ser el mismo producto y a cuál va cada uno. Lo
/// que no se nombra se queda con el producto revisado. <c>moves</c> va en el orden en que la pantalla los muestra; el índice es el que
/// nombran los errores de campo (<c>moves[1].newProduct.code</c>).
/// </summary>
public sealed record SplitProductReviewRequest(IReadOnlyList<ProductReviewMove?>? Moves);

/// <summary>
/// Un origen que se separa: a un producto propio que ya existe (<c>VariantId</c>) o a uno nuevo que se crea en el mismo guardado
/// (<c>NewProduct</c>); uno solo de los dos. Implementa <see cref="ISupplierProductTarget"/> para compartir las reglas del destino con
/// el vínculo de un producto del proveedor.
/// </summary>
public sealed record ProductReviewMove(
    Guid SupplierId, Guid SupplierVariantId, Guid? VariantId, NewSupplierProductRequest? NewProduct) : ISupplierProductTarget;
