using System.Diagnostics.Metrics;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Lo que el host de la prueba dice de su conexión a Valkey por métricas: el gauge <c>qep.valkey.connected</c> y los respaldos
/// del área de limitadores en <c>qep.valkey.fallbacks</c>. El filtro por <c>Meter.Scope</c> deja ver sólo este host: varios corren en el
/// mismo proceso. Sirve para dos cosas: esperar por estado (y no por tiempo) a que el host tenga Valkey antes de la primera request, y
/// afirmar al final que el limitador nunca cayó a su memoria, que es lo que volvía muda la roja de «dos hosts».</summary>
internal sealed class ValkeyConnectionRecorder : IDisposable
{
    private const string ConnectedInstrument = "qep.valkey.connected";

    private const string FallbacksInstrument = "qep.valkey.fallbacks";

    // La etiqueta `area` del área de limitadores (ValkeyAreas.TagOf(ValkeyArea.RateLimiting), interno de Bootstrapper). Una copia a mano:
    // ValkeyAreaTagTests (Bootstrapper.UnitTests) fija el valor del lado de producción y falla si cambia.
    private const string RateLimitingArea = "rate_limiting";

    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(100);

    private readonly string _host;
    private readonly MeterListener _listener = new();
    private readonly List<string> _rateLimitingFallbacks = [];
    private int _connected = -1;

    public ValkeyConnectionRecorder(string host, IMeterFactory factory)
    {
        _host = host;
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if ((instrument.Name == ConnectedInstrument || instrument.Name == FallbacksInstrument)
                && ReferenceEquals(instrument.Meter.Scope, factory))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<int>((_, value, _, _) => Volatile.Write(ref _connected, value));
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            string? area = null;
            string? reason = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "area")
                {
                    area = tag.Value as string;
                }
                else if (tag.Key == "reason")
                {
                    reason = tag.Value as string;
                }
            }

            if (area == RateLimitingArea && value > 0)
            {
                lock (_rateLimitingFallbacks)
                {
                    _rateLimitingFallbacks.Add(reason ?? "?");
                }
            }
        });
        _listener.Start();
    }

    /// <summary>Espera, leyendo el gauge, a que el host tenga conectado su cliente de Valkey. Sin ese estado el limitador cuenta en la
    /// memoria del host y la prueba no mide lo que dice medir.</summary>
    public async Task WaitUntilConnectedAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            while (true)
            {
                _listener.RecordObservableInstruments();
                if (Volatile.Read(ref _connected) == 1)
                {
                    return;
                }

                await Task.Delay(PollEvery, limit.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"El host {_host} no conectó con Valkey en {timeout.TotalSeconds:0} s (qep.valkey.connected = {Volatile.Read(ref _connected)}): "
                + "el limitador contaría en la memoria de ese host y la prueba no mediría el cupo compartido.");
        }
    }

    /// <summary>Afirma que ninguna operación del área de limitadores cayó al respaldo de memoria de este host. Si una cayó (una operación
    /// pasó el tope por la carga), la prueba falla diciéndolo y no con un «esperaba 429, llegó 200».</summary>
    public void AssertNoRateLimitingFallbacks()
    {
        string[] reasons;
        lock (_rateLimitingFallbacks)
        {
            reasons = [.. _rateLimitingFallbacks];
        }

        Assert.True(
            reasons.Length == 0,
            $"El limitador del host {_host} cayó a la memoria {reasons.Length} vez/veces ({string.Join(", ", reasons)}): el cupo dejó de ser compartido.");
    }

    public void Dispose() => _listener.Dispose();
}
