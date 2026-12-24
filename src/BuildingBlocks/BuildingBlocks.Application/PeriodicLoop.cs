using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BuildingBlocks.Application;

/// <summary>
/// Cuándo corre el primer tick de un worker periódico y cada cuánto corren los demás (tarjeta 594). El primer tick es explícito porque hoy
/// hay tres comportamientos reales y cambiarlo sería un cambio de comportamiento: se elige al construir el horario, sin valor por defecto.
/// </summary>
public sealed record PeriodicSchedule
{
    private PeriodicSchedule(string worker, TimeSpan interval, TimeSpan initialDelay, bool firstTickImmediately)
    {
        if (string.IsNullOrWhiteSpace(worker))
        {
            throw new ArgumentException("The worker name labels its metric and cannot be empty.", nameof(worker));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(initialDelay, TimeSpan.Zero);
        Worker = worker;
        Interval = interval;
        InitialDelay = initialDelay;
        FirstTickImmediately = firstTickImmediately;
    }

    /// <summary>El valor de la etiqueta <c>worker</c> de la métrica: el nombre de la clase.</summary>
    public string Worker { get; }

    public TimeSpan Interval { get; }

    /// <summary>Lo que se espera antes de crear el temporizador; cero si no hay espera inicial.</summary>
    public TimeSpan InitialDelay { get; }

    /// <summary><c>true</c> si el primer tick corre apenas pasa la espera inicial; <c>false</c> si espera antes un intervalo.</summary>
    public bool FirstTickImmediately { get; }

    /// <summary>El primer tick corre al arrancar, y los demás cada <paramref name="interval"/>.</summary>
    public static PeriodicSchedule Immediately(string worker, TimeSpan interval) => new(worker, interval, TimeSpan.Zero, true);

    /// <summary>El primer tick corre al cumplirse el primer <paramref name="interval"/>.</summary>
    public static PeriodicSchedule AfterInterval(string worker, TimeSpan interval) => new(worker, interval, TimeSpan.Zero, false);

    /// <summary>Espera <paramref name="delay"/>, corre el primer tick y sigue cada <paramref name="interval"/>.</summary>
    public static PeriodicSchedule AfterDelay(string worker, TimeSpan delay, TimeSpan interval) => new(worker, interval, delay, true);
}

/// <summary>
/// El ciclo de los workers periódicos (tarjeta 594): primer tick, intervalo, parada, errores y métrica en un solo sitio. Lo que cada worker
/// decide (qué buscar, cuándo parar, la marca contra réplicas y la transacción) queda en su <c>tick</c>.
/// <para>La cadencia cuenta desde el comienzo del tick y un tick largo no se solapa con el siguiente. Sólo la cancelación de
/// <c>stoppingToken</c> termina el ciclo, y termina sin lanzar: cualquier otra excepción, incluida una cancelación ajena (un timeout HTTP),
/// llama a <c>onFailure</c> y el ciclo sigue.</para>
/// <para>Cada tick se mide en el histograma <c>qep.worker.tick.duration</c> (segundos) del meter <c>Qep.Workers</c>, con las etiquetas
/// <c>worker</c> y <c>outcome</c> (<c>ok</c> o <c>failed</c>). Un tick cortado por el apagado no se mide.</para>
/// <para><b>Límite de <c>failed</c>:</b> sólo cubre lo que sube al ciclo. Un worker que atrapa su propio fallo dentro del tick
/// (<c>HrBirthdayDeliveryWorker</c>, <c>TaskNoticeEscalationWorker</c>, el paso de mover de <c>PaymentProofMoveWorker</c>) y los fallos por
/// tenant que <c>TenantSweep</c> aísla terminan en <c>ok</c>: una alerta sobre <c>failed</c> no ve lo que el worker o <c>TenantSweep</c>
/// atrapan por dentro.</para>
/// </summary>
public static class PeriodicLoop
{
    public const string MeterName = "Qep.Workers";
    public const string TickDurationName = "qep.worker.tick.duration";
    public const string OutcomeOk = "ok";
    public const string OutcomeFailed = "failed";

    private static readonly Meter WorkerMeter = new(MeterName);

    // Segundos, de un tick de milisegundos (un DELETE por fecha) a uno de diez minutos (una pasada larga por tenants): sin estos límites el
    // histograma usaría los de milisegundos del SDK y todo caería en el último cubo.
    private static readonly Histogram<double> TickDuration =
        WorkerMeter.CreateHistogram<double>(
            TickDurationName,
            unit: "s",
            description: "Duration of one tick of a periodic worker.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.01, 0.05, 0.1, 0.5, 1, 5, 10, 30, 60, 300, 600] });

    /// <param name="schedule">Cuándo corre el primer tick y cada cuánto los demás.</param>
    /// <param name="tick">Una pasada. Puede lanzar: el ciclo la registra y sigue.</param>
    /// <param name="onFailure">Obligatorio. Cada worker conserva su <c>LoggerMessage</c>: el ciclo no registra por él.</param>
    /// <param name="stoppingToken">El apagado del host. Es lo único que termina el ciclo.</param>
    /// <param name="time">Para las pruebas: gobierna la espera, el temporizador y la medida de cada tick.</param>
    public static async Task RunAsync(
        PeriodicSchedule schedule,
        Func<CancellationToken, Task> tick,
        Action<Exception> onFailure,
        CancellationToken stoppingToken,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(tick);
        ArgumentNullException.ThrowIfNull(onFailure);
        time ??= TimeProvider.System;

        try
        {
            // Un tick que termina sin esperar no puede retener el arranque de los demás servicios del host.
            await Task.Yield();
            if (schedule.InitialDelay > TimeSpan.Zero)
            {
                await Task.Delay(schedule.InitialDelay, time, stoppingToken).ConfigureAwait(false);
            }

            // El temporizador nace después de la espera inicial y antes del primer tick: la cadencia cuenta desde el comienzo del tick.
            using var timer = new PeriodicTimer(schedule.Interval, time);
            if (!schedule.FirstTickImmediately && !await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                return;
            }

            do
            {
                await RunTickAsync(schedule, tick, onFailure, time, stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // El apagado termina el ciclo sin lanzar.
        }
    }

    private static async Task RunTickAsync(
        PeriodicSchedule schedule,
        Func<CancellationToken, Task> tick,
        Action<Exception> onFailure,
        TimeProvider time,
        CancellationToken stoppingToken)
    {
        var started = time.GetTimestamp();
        try
        {
            await tick(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Record(schedule, started, time, OutcomeFailed);
            onFailure(exception);
            return;
        }

        Record(schedule, started, time, OutcomeOk);
    }

    private static void Record(PeriodicSchedule schedule, long started, TimeProvider time, string outcome) =>
        TickDuration.Record(
            time.GetElapsedTime(started).TotalSeconds,
            new KeyValuePair<string, object?>("worker", schedule.Worker),
            new KeyValuePair<string, object?>("outcome", outcome));
}
