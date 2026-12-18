namespace Modules.Purchases.Domain;

/// <summary>
/// Una retención del desglose que llegó con la aprobación del mayorista (spec 2026-12-17 rama 1 R1), guardada en la orden
/// de compra para el detalle, el PDF y el correo. Columnas planas: a diferencia de <c>DocumentWithholding</c> de
/// cotizaciones acá no hay una entidad de tasa a la que referenciar — nombre, tasa, base y monto son la foto que reportó
/// el pedido. Owned: viaja siempre con la orden, como el historial.
/// </summary>
public sealed class PurchaseOrderWithholding
{
    // EF Core materializa por acá; el único punto de entrada es la aprobación del mayorista.
    private PurchaseOrderWithholding()
    {
        Name = string.Empty;
    }

    internal PurchaseOrderWithholding(WholesalerWithholding withholding, int sequence)
    {
        Name = withholding.Name;
        TaxRatePercent = withholding.TaxRatePercent;
        Base = withholding.Base;
        Amount = withholding.Amount;
        Sequence = sequence;
    }

    /// <summary>Posición en el desglose; la orden la estampa al guardarla (como los ordinales de las líneas).</summary>
    public int Sequence { get; private set; }

    /// <summary>Nombre de la retención tal cual la reporta el pedido del mayorista (<c>Retefuente</c>, <c>Rete Ica</c>…).</summary>
    public string Name { get; private set; }

    /// <summary>Tasa de la retención en porcentaje (<c>2.5</c> para el 2,5 %).</summary>
    public decimal TaxRatePercent { get; private set; }

    /// <summary>Base sobre la que se aplicó la retención, sin IVA y sin el envío.</summary>
    public decimal Base { get; private set; }

    /// <summary>Monto retenido.</summary>
    public decimal Amount { get; private set; }
}