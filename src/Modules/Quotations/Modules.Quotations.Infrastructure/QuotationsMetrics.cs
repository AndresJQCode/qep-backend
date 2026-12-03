using System.Diagnostics.Metrics;

namespace Modules.Quotations.Infrastructure;

/// <summary>
/// <c>qep.quotations.wms_packed.failures</c> (spec WMS T7 §5.6): un intento fallido de aplicar <c>wms.outbound.packed.v1</c>, o un payload roto
/// que se marcó sin efecto. El mensaje se reintenta siempre (5 s, 30 s, 5 min), así que sin este contador un pedido empacado que se queda sin
/// preparar sólo se vería en el log. Copia de <c>PurchasesMetrics</c>; sin tenant ni pedido (cardinalidad).
/// </summary>
internal sealed class QuotationsMetrics
{
    public const string MeterName = "Qep.Quotations";

    private readonly Counter<long> _wmsPackedFailures;

    public QuotationsMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        Meter = meterFactory.Create(MeterName);
        _wmsPackedFailures = Meter.CreateCounter<long>(
            "qep.quotations.wms_packed.failures",
            unit: "{attempt}",
            description: "Failed attempts to apply wms.outbound.packed.v1 to an order.");
    }

    public Meter Meter { get; }

    public void RecordWmsPackedFailure() => _wmsPackedFailures.Add(1);
}
