using System.Diagnostics.Metrics;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Las mediciones de <c>qep.webhook.discarded</c> del host de la prueba: el filtro por <c>Meter.Scope</c> evita que las
/// pruebas en paralelo se crucen. Los ceros son la semilla de las series de la alerta (<c>MessagingMetricsTests</c>), no descartes.</summary>
internal sealed class WebhookDiscardRecorder : IDisposable
{
    private const string InstrumentName = "qep.webhook.discarded";

    private readonly MeterListener _listener = new();
    private readonly List<(long Value, string? Provider, string? Reason)> _measurements = [];

    public WebhookDiscardRecorder(IMeterFactory factory)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Name == InstrumentName && ReferenceEquals(instrument.Meter.Scope, factory))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            if (value == 0)
            {
                return;
            }

            string? provider = null;
            string? reason = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "provider")
                {
                    provider = tag.Value as string;
                }
                else if (tag.Key == "reason")
                {
                    reason = tag.Value as string;
                }
            }

            lock (_measurements)
            {
                _measurements.Add((value, provider, reason));
            }
        });
        _listener.Start();
    }

    public IReadOnlyList<(long Value, string? Provider, string? Reason)> Measurements
    {
        get
        {
            lock (_measurements)
            {
                return [.. _measurements];
            }
        }
    }

    public void Dispose() => _listener.Dispose();
}
