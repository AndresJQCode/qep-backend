namespace Modules.Purchases.Application;

/// <summary>
/// A qué producto propio corresponde un producto del proveedor (tarjeta 611), tal como la pantalla de «Vincular» lo dibuja.
/// </summary>
/// <remarks>BFF: <c>Pending</c> es el único interruptor que la pantalla lee. Con <c>Pending = true</c> el producto propio todavía no
/// existe (se crea cuando el mayorista confirma) y <c>VariantId</c> viaja <c>null</c>, pero <c>Code</c> y <c>Name</c> traen los que
/// el comprador eligió; así la fila se pinta igual que una vinculada y la pantalla no necesita pedir el catálogo propio. Un vínculo
/// cuya variante ya no existe no llega como <c>OwnProductDto</c>: se lee como «sin vincular».</remarks>
public sealed record OwnProductDto(Guid? VariantId, string Code, string Name, bool Pending);

/// <summary>Un producto propio que el comprador puede elegir al vincular.</summary>
/// <remarks>BFF: <c>SameCode</c> sólo avisa que el código propio es igual al del proveedor; nunca viene elegido, porque dos
/// productos distintos pueden compartir código y elegir por código fue justo el cruce que esta tarjeta evita. <c>Stock</c> es el
/// existente propio sumado entre bodegas: <c>null</c> = sin dato de inventario (el módulo apagado, el producto no lo maneja o quien
/// consulta no tiene <c>wms.stock.read</c>), 0 = lo maneja y no hay saldo. La pantalla no distingue entre esos motivos del
/// <c>null</c> y sólo deja la celda vacía: le basta, y separarlos filtraría a quien no puede leer el WMS que el módulo está encendido. <c>SupplierNames</c> son los proveedores que ya le venden este producto,
/// para que el comprador vea que el mismo producto propio ya tiene otro origen.</remarks>
public sealed record LinkCandidateDto(
    Guid VariantId,
    string Code,
    string Name,
    string? ThumbnailUrl,
    decimal? Stock,
    IReadOnlyList<string> SupplierNames,
    bool SameCode);

/// <summary>
/// Los candidatos para vincular un producto del proveedor y el código sugerido si el comprador prefiere crear uno nuevo.
/// </summary>
/// <remarks>BFF: <c>SuggestedCode</c> es el código del proveedor si está libre en el catálogo propio y entre los vínculos pendientes;
/// si no, el primero libre con sufijo (<c>001-2</c>, <c>001-3</c>…). Lo calcula el backend porque el frontend no ve los códigos
/// pendientes de otros vínculos.</remarks>
public sealed record LinkCandidatesDto(string SuggestedCode, IReadOnlyList<LinkCandidateDto> Items);

/// <summary>El producto propio nuevo que se crea cuando el mayorista confirma.</summary>
public sealed record NewSupplierProductRequest(string? Name, string? Code);

/// <summary>
/// El cuerpo de <c>POST /supplier-products</c>: el producto del proveedor y uno solo de <c>VariantId</c> (un producto propio) o
/// <c>NewProduct</c> (uno por crear).
/// </summary>
public sealed record LinkSupplierProductRequest(
    Guid SupplierId,
    Guid SupplierVariantId,
    Guid? VariantId,
    NewSupplierProductRequest? NewProduct);

/// <summary>La respuesta del alta. Sin <c>Location</c>: no hay <c>GET</c> del recurso, el vínculo se lee en el catálogo.</summary>
public sealed record SupplierProductDto(Guid Id, Guid SupplierId, Guid SupplierVariantId, OwnProductDto OwnProduct);
