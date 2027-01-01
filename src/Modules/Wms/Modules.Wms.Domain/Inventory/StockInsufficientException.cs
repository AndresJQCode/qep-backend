using BuildingBlocks.Domain;

namespace Modules.Wms.Domain.Inventory;

/// <summary>El origen no tiene saldo para el movimiento. Lleva la clave y lo disponible para que la pantalla diga cuánto falta
/// sin otra consulta; a quien no puede ver el saldo se le responde la de <see cref="WithoutAvailable"/>.</summary>
public sealed class StockInsufficientException : DomainException, IHasProblemExtensions
{
    private const string AvailableKey = "available";

    public StockInsufficientException(string locationCode, Guid variantId, string? lotCode, decimal available)
        : this(new Dictionary<string, object?>
        {
            ["locationCode"] = locationCode,
            ["variantId"] = variantId,
            ["lotCode"] = lotCode,
            [AvailableKey] = available,
        })
    {
    }

    private StockInsufficientException(IReadOnlyDictionary<string, object?> extensions)
        : base(WmsErrorCodes.StockInsufficient, "No hay suficiente saldo en la ubicación de origen.") =>
        ProblemExtensions = extensions;

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; }

    /// <summary>La misma sin cuánto queda: el saldo es lo que un conteo a ciegas no puede decir.</summary>
    public StockInsufficientException WithoutAvailable() =>
        new(ProblemExtensions.Where(pair => pair.Key != AvailableKey).ToDictionary(pair => pair.Key, pair => pair.Value));
}
