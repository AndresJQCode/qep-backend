namespace BuildingBlocks.Domain.Identification;

/// <summary>
/// 422 de un documento a consumidor final que pasa el tope de la factura simplificada (España:
/// 400 EUR). Un solo tipo con el código por parámetro: el código es del agregado que lo lanza
/// (<c>quotation.billing.final_consumer_over_limit</c>, <c>order.billing.final_consumer_over_limit</c>,
/// <c>pos.sale.final_consumer_over_limit</c>) y las extensiones <c>limit</c> y <c>currency</c> son
/// las mismas en los tres; la pantalla traduce por <c>code</c> y no calcula el tope.
/// </summary>
public sealed class FinalConsumerOverLimitException(string code, decimal limit, string currency)
    : DomainException(code, "The total exceeds the limit allowed for a simplified invoice to the final consumer."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } =
        new Dictionary<string, object?> { ["limit"] = limit, ["currency"] = currency };
}
