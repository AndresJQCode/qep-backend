namespace Modules.Quotations.Domain;

/// <summary>
/// Lo que cabe en las columnas de una cotización o un pedido (tarjeta 753). No son topes de negocio: pasarlos hace que
/// Npgsql tire 22003 y la API responda 500.
/// </summary>
public static class DocumentAmountLimits
{
    /// <summary>El mayor importe de una columna <c>numeric(14,2)</c>.</summary>
    public const decimal MaxAmount = 999_999_999_999.99m;

    /// <summary>La mayor cantidad de una línea: la columna es <c>numeric(10,2)</c>.</summary>
    public const decimal MaxQuantity = 99_999_999.99m;

    /// <summary>Lanza <c>{errorPrefix}.total_too_large</c> si algún importe no cabe en su columna.</summary>
    internal static void EnsureFit(string errorPrefix, params ReadOnlySpan<decimal> amounts)
    {
        foreach (var amount in amounts)
        {
            if (Math.Abs(amount) > MaxAmount)
            {
                throw new QuotationsDomainException(
                    $"{errorPrefix}.total_too_large",
                    "An amount of the document is larger than the maximum that can be stored.");
            }
        }
    }
}
