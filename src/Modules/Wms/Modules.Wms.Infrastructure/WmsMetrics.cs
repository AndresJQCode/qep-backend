using System.Diagnostics.Metrics;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Infrastructure;

/// <summary>Métricas de Bodegas (RNF-11). El meter lleva el prefijo <c>Qep.</c>, que el exportador ya recoge: el módulo no referencia
/// la infraestructura de observabilidad. Sin etiqueta de tenant.</summary>
internal sealed class WmsMetrics : IWmsConfirmMetrics
{
    public const string MeterName = "Qep.Wms";

    private readonly Counter<long> _movements;
    private readonly Histogram<double> _confirmDuration;
    private readonly Counter<long> _documentsStopped;
    private readonly Counter<long> _linesSkipped;
    private long _balanceDrift;
    private long _partitionMissing;
    private long _reconciliationFailed;

    public WmsMetrics(IMeterFactory meterFactory)
    {
        Meter = meterFactory.Create(MeterName);
        _movements = Meter.CreateCounter<long>("qep.wms.movements", description: "Stock movements written to the ledger.");
        _documentsStopped = Meter.CreateCounter<long>(
            "qep.wms.inventory.documents_stopped",
            description: "Documents of the basic inventory whose event failed ten times and was stopped; they wait for an administrator to retry or discard it.");
        _linesSkipped = Meter.CreateCounter<long>(
            "qep.wms.inventory.lines_skipped",
            description: "Document lines the basic inventory did not move, by reason.");
        _confirmDuration = Meter.CreateHistogram(
            "qep.wms.confirm.duration",
            unit: "ms",
            description: "Milliseconds to confirm a document against the ledger.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [10, 50, 150, 500, 1000, 2000, 5000] });
        Meter.CreateObservableGauge(
            "qep.wms.balance.drift",
            () => Volatile.Read(ref _balanceDrift),
            description: "Balance keys that differed from the ledger in the last reconciliation.");
        Meter.CreateObservableGauge(
            "qep.wms.partition.missing",
            () => Volatile.Read(ref _partitionMissing),
            description: "1 when the partition of the current or the next month is missing.");
        Meter.CreateObservableGauge(
            "qep.wms.reconciliation.failed",
            () => Volatile.Read(ref _reconciliationFailed),
            description: "Warehouses the last reconciliation could not check; the drift gauge does not include them.");
    }

    public Meter Meter { get; }

    public void RecordMovements(MovementReason reason, int count) =>
        _movements.Add(count, new KeyValuePair<string, object?>("reason", reason.ToString()));

    public void RecordLineSkipped(string reason) =>
        _linesSkipped.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void RecordDocumentStopped() => _documentsStopped.Add(1);

    public void RecordConfirmDuration(double milliseconds) => _confirmDuration.Record(milliseconds);

    public void SetBalanceDrift(long keys) => Volatile.Write(ref _balanceDrift, keys);

    public void SetReconciliationFailed(long warehouses) => Volatile.Write(ref _reconciliationFailed, warehouses);

    public void SetPartitionMissing(bool missing) => Volatile.Write(ref _partitionMissing, missing ? 1 : 0);
}
