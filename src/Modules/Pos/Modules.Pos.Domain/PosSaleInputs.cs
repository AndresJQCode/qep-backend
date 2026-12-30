using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Domain;

/// <summary>Una línea ya resuelta contra el catálogo: el precio y la tasa son los de ahora.</summary>
/// <param name="VariantId">La variante que se vende (spec 2026-10-20 §4): la línea es por variante.</param>
/// <param name="ProductId">El producto dueño de la variante, para agrupar por producto en reportes.</param>
/// <param name="UnitCost">El costo unitario manual del catálogo en la moneda de la caja, o null si la
/// variante no tiene (spec 2026-11-10 §4.2). Nunca sale en una respuesta del POS.</param>
/// <param name="ProductName">El nombre visible de la variante; la línea lo recorta a
/// <see cref="PosSaleLine.ProductNameMaxLength"/>.</param>
/// <param name="FixedLineTotal">El importe ya calculado de la línea (spec 913), cuando cantidad × precio redondeada no es lo que se
/// cobra: una parte de un plato. Cantidad y precio se guardan como vienen. No lleva descuento.</param>
/// <param name="CheckItemId">El plato de la mesa que esta línea paga (spec 913); nulo en mostrador.</param>
public sealed record PosSaleLineInput(
    Guid VariantId,
    Guid ProductId,
    string ProductCode,
    string ProductName,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountPercentage,
    int TaxPercentage,
    decimal? UnitCost = null,
    decimal? FixedLineTotal = null,
    CheckItemId? CheckItemId = null);

/// <summary>Cash trae sólo Tendered (el Amount lo calcula el dominio); Card/Transfer traen Amount.</summary>
public sealed record PosPaymentInput(
    PosPaymentMethod Method,
    decimal? Amount,
    decimal? Tendered,
    string? Reference);

/// <summary>Desglose de IVA por tasa para el ticket.</summary>
public sealed record PosTaxBreakdownEntry(int TaxPercentage, decimal Base, decimal TaxAmount);

/// <summary>
/// La foto del cliente al vender (spec 2026-10-14, decisión 8): se copia a la venta y no hay FK, así que
/// renombrar o desactivar al cliente después no cambia el ticket.
/// </summary>
public sealed record PosSaleCustomer(Guid Id, string Name, string? IdentificationType, string? IdentificationNumber);
