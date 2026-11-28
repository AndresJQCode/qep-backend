using System.Diagnostics.Metrics;

namespace Modules.Purchases.Infrastructure;

/// <summary>
/// <c>qep.purchases.inbound_closed.failures</c> (spec T3a §12 minor): un intento fallido de aplicar <c>wms.inbound.closed.v1</c>.
/// El mensaje se reintenta siempre (5 s, 30 s, 5 min), así que sin este contador una orden que se queda en <c>Confirmed</c> con el
/// documento ya cerrado sólo se vería en el log. El meter lleva el prefijo <c>Qep.</c>, que el exportador ya recoge. Sin tenant ni orden
/// (cardinalidad): se buscan por el mensaje del log.
/// </summary>
internal sealed class PurchasesMetrics
{
    public const string MeterName = "Qep.Purchases";

    private readonly Counter<long> _inboundClosedFailures;

    public PurchasesMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        Meter = meterFactory.Create(MeterName);
        _inboundClosedFailures = Meter.CreateCounter<long>(
            "qep.purchases.inbound_closed.failures",
            unit: "{attempt}",
            description: "Failed attempts to apply wms.inbound.closed.v1 to a purchase order.");
    }

    public Meter Meter { get; }

    public void RecordInboundClosedFailure() => _inboundClosedFailures.Add(1);
}
