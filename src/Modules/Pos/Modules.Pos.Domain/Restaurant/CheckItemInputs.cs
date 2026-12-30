namespace Modules.Pos.Domain.Restaurant;

/// <summary>Un plato ya resuelto contra el catálogo: su foto, su precio y su tasa.</summary>
public sealed record CheckItemInput(
    Guid VariantId,
    Guid ProductId,
    string ProductCode,
    string ProductName,
    decimal Quantity,
    decimal UnitPrice,
    int TaxPercentage,
    string? Note,
    bool SkipsKitchen = false);

/// <summary>Lo que pidió el cliente por un plato; con esto se reconoce el reenvío de una comanda.</summary>
public sealed record RequestedCheckItem(Guid VariantId, decimal Quantity, string? Note);

/// <summary>Un plato elegido para cobrar y la cantidad que se cobra de él (spec 913).</summary>
public sealed record CheckItemSelection(CheckItemId ItemId, decimal Quantity);

/// <summary>Lo que una venta paga de un plato: la cantidad y su importe ya redondeado.</summary>
public sealed record CheckItemCharge(CheckItem Item, decimal Quantity, decimal Amount);
