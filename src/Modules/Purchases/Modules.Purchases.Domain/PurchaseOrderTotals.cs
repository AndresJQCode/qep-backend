namespace Modules.Purchases.Domain;

/// <summary>
/// Totales de una orden: subtotal sin IVA, IVA y la suma de los dos.
/// <para>Spec 2026-12-17 rama 1: la foto de envío, excedente de IVA y retenciones que llega con la aprobación del
/// mayorista (R1/R2) también viaja acá, y <see cref="NetTotal"/> es lo que se paga después de retenciones (R5). Una orden
/// aprobada antes del cambio la trae toda en cero (R6).</para>
/// </summary>
public sealed record PurchaseOrderTotals(
    decimal Subtotal,
    decimal Tax,
    decimal Total,
    decimal FreightSubtotal = 0m,
    decimal FreightTax = 0m,
    bool VatSurplus = false,
    decimal RetentionAmount = 0m)
{
    /// <summary>Lo que se paga después de restar las retenciones: restan del neto, no del total — el total sigue siendo lo facturado (R5).</summary>
    public decimal NetTotal => Total - RetentionAmount;

    /// <summary>
    /// Desglose de retenciones (nombre, base, %, monto) que llegó con la aprobación; vacío si la orden se aprobó antes del
    /// cambio (R6). No participa de la igualdad: es un desglose, no una cifra.
    /// </summary>
    public IReadOnlyList<WholesalerWithholding> Withholdings { get; init; } = [];

    // Un record compara sus propiedades por referencia: dos desgloses iguales en contenido no serían iguales. La igualdad
    // es por cifras, como la de los totales de antes del cambio.
    public bool Equals(PurchaseOrderTotals? other) =>
        other is not null
        && (Subtotal, Tax, Total, FreightSubtotal, FreightTax, VatSurplus, RetentionAmount)
            == (other.Subtotal, other.Tax, other.Total, other.FreightSubtotal, other.FreightTax, other.VatSurplus, other.RetentionAmount);

    public override int GetHashCode() =>
        HashCode.Combine(Subtotal, Tax, Total, FreightSubtotal, FreightTax, VatSurplus, RetentionAmount);
}

/// <summary>Subtotal sin IVA e IVA de una línea, ya redondeados; <see cref="Total"/> es lo que la línea vale con IVA.</summary>
public readonly record struct PurchaseOrderLineAmounts(decimal Subtotal, decimal Tax)
{
    public decimal Total => Subtotal + Tax;
}

/// <summary>
/// La única aritmética del módulo (D-19): la usan la línea, los totales de la orden y la vista previa, así que el total
/// que pinta la vista previa y el que guarda el alta no pueden divergir. Costos sin IVA; el IVA se suma encima. Cada
/// subtotal e IVA de línea se redondea a 2 decimales <c>AwayFromZero</c>, como <c>DocumentTotals</c> de cotizaciones, y
/// los totales suman esos valores ya redondeados.
/// <para>Spec 2026-12-17: una línea vinculada al mayorista no sigue esa cuenta sino la de su pedido
/// (<see cref="VatIncluded"/>), para que los totales de la orden y del pedido sean los mismos.</para>
/// </summary>
public static class PurchaseOrderMath
{
    private const int MoneyDecimals = 2;

    public static decimal Subtotal(decimal quantity, decimal unitCost) => Round(quantity * unitCost);

    public static decimal Tax(decimal subtotal, decimal taxRatePercent) => Round(subtotal * taxRatePercent / 100m);

    /// <summary>La cuenta de la orden externa (D-19): costo sin IVA por la cantidad y el IVA encima.</summary>
    public static PurchaseOrderLineAmounts TaxOnTop(decimal quantity, decimal unitCost, decimal taxRatePercent)
    {
        var subtotal = Subtotal(quantity, unitCost);
        return new PurchaseOrderLineAmounts(subtotal, Tax(subtotal, taxRatePercent));
    }

    /// <summary>
    /// La cuenta del pedido del mayorista (spec 2026-12-17 R1, calca <c>VatIncludedLine.Compute</c> con descuento 0): el total
    /// es la cantidad por el precio con IVA, redondeado; el IVA se extrae de ese total (<c>total × tasa / (100 + tasa)</c>, no
    /// <c>/ 100</c>: el precio ya lo trae) y el subtotal sin IVA es lo que queda. Así la línea vale al centavo lo mismo que en
    /// el pedido, y subtotal + IVA = total sin el centavo que dejaba redondear el neto primero.
    /// </summary>
    public static PurchaseOrderLineAmounts VatIncluded(decimal quantity, decimal grossUnitPrice, decimal taxRatePercent)
    {
        var total = Round(quantity * grossUnitPrice);
        var tax = Round(total * taxRatePercent / (100m + taxRatePercent));
        return new PurchaseOrderLineAmounts(total - tax, tax);
    }

    /// <summary>
    /// La cuenta que le toca a una línea: con precio con IVA (línea vinculada), la del mayorista; si no, la del costo sin IVA.
    /// Nula si no hay ni lo uno ni lo otro (línea vinculada sin precio). Es la única que deciden la línea y la vista previa.
    /// </summary>
    public static PurchaseOrderLineAmounts? Line(
        decimal quantity, decimal? unitCost, decimal? grossUnitPrice, decimal taxRatePercent) =>
        grossUnitPrice is { } gross ? VatIncluded(quantity, gross, taxRatePercent)
        : unitCost is { } cost ? TaxOnTop(quantity, cost, taxRatePercent)
        : null;

    /// <summary>
    /// Precio unitario sin IVA a partir de uno con IVA incluido (D-9): la lista del mayorista lleva IVA y los costos de
    /// compras no.
    /// </summary>
    public static decimal NetOfVat(decimal grossUnitPrice, decimal taxRatePercent) =>
        Round(grossUnitPrice * 100m / (100m + taxRatePercent));

    /// <summary>
    /// Spec 2026-12-18 (R2): las líneas más el envío y las retenciones escritos a mano. Sólo suma: total = subtotal + IVA + envío +
    /// IVA del envío; la retención es la suma de los montos y resta del neto. Sin excedente de IVA. Es lo que usa la vista previa; el
    /// alta lo guarda y <see cref="PurchaseOrder.Totals"/> hace la misma suma.
    /// </summary>
    public static PurchaseOrderTotals Sum(IEnumerable<(decimal Subtotal, decimal Tax)> lines, ManualCharges? charges)
    {
        var totals = Sum(lines);
        if (charges is null)
        {
            return totals;
        }

        return totals with
        {
            Total = totals.Total + charges.FreightSubtotal + charges.FreightTax,
            FreightSubtotal = charges.FreightSubtotal,
            FreightTax = charges.FreightTax,
            RetentionAmount = charges.Withholdings.Sum(withholding => withholding.Amount),
            Withholdings = charges.Withholdings,
        };
    }

    public static PurchaseOrderTotals Sum(IEnumerable<(decimal Subtotal, decimal Tax)> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var subtotal = 0m;
        var tax = 0m;
        foreach (var line in lines)
        {
            subtotal += line.Subtotal;
            tax += line.Tax;
        }

        return new PurchaseOrderTotals(subtotal, tax, subtotal + tax);
    }

    private static decimal Round(decimal value) => Math.Round(value, MoneyDecimals, MidpointRounding.AwayFromZero);
}
