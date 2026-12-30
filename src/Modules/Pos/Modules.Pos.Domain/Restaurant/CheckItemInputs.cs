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
