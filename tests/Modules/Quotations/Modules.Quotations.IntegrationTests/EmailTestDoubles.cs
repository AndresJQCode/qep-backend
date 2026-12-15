using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El canal de correo de las pruebas de cotizaciones de proyecto (spec 2026-12-15 de envío): no sale a ningún proveedor; anota cada
/// intento y puede fallar o quedarse esperando <b>por dirección</b>, así una prueba hace fallar o retiene el suyo sin tocar los de las
/// demás pruebas del host compartido (cada una escribe a un cliente con su propio correo). Un intento que falla queda en
/// <see cref="Attempts"/> —con el enlace que llevaba, que es lo que prueba que ese token quedó revocado— y no en <see cref="Sent"/>.
/// </summary>
internal sealed class RecordingEmailChannel : IEmailChannel
{
    /// <summary>Lo que dice el proveedor al rechazar: lleva la dirección, como los reales, para ejercer que el log no la repita.</summary>
    public const string FailureText = "provider rejected the message for";

    private readonly ConcurrentQueue<EmailMessage> _attempts = new();
    private readonly ConcurrentQueue<EmailMessage> _sent = new();
    private readonly ConcurrentDictionary<string, bool> _failFor = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Gate> _gates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Todo lo que llegó al canal, hayan salido o no.</summary>
    public IReadOnlyCollection<EmailMessage> Attempts => _attempts;

    /// <summary>Sólo lo que el proveedor aceptó.</summary>
    public IReadOnlyCollection<EmailMessage> Sent => _sent;

    public IReadOnlyList<EmailMessage> SentTo(string address) =>
        [.. _sent.Where(message => string.Equals(message.ToAddress, address, StringComparison.OrdinalIgnoreCase))];

    public IReadOnlyList<EmailMessage> AttemptsTo(string address) =>
        [.. _attempts.Where(message => string.Equals(message.ToAddress, address, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Los envíos a esa dirección fallan (como el proveedor que rechaza) hasta <see cref="StopFailing"/>.</summary>
    public void FailFor(string address) => _failFor[address] = true;

    public void StopFailing(string address) => _failFor.TryRemove(address, out _);

    /// <summary>
    /// Un freno por dirección: el siguiente envío a ella se queda esperando hasta <see cref="Release"/>, que es como una prueba
    /// reproduce el doble clic sin dormir. Devuelve una tarea que termina cuando el envío ya está dentro del canal.
    /// </summary>
    public Task Hold(string address)
    {
        var gate = new Gate();
        _gates[address] = gate;
        return gate.Arrived.Task;
    }

    public void Release(string address)
    {
        if (_gates.TryRemove(address, out var gate))
        {
            gate.Open.TrySetResult();
        }
    }

    /// <summary>Sin anotaciones, sin fallas y sin frenos, como al crear la fábrica (lo llama el pool al devolver el par).</summary>
    public void Reset()
    {
        foreach (var address in _gates.Keys)
        {
            Release(address);
        }

        _failFor.Clear();
        _attempts.Clear();
        _sent.Clear();
    }

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        _attempts.Enqueue(message);
        if (_gates.TryGetValue(message.ToAddress, out var gate))
        {
            gate.Arrived.TrySetResult();
            await gate.Open.Task.WaitAsync(cancellationToken);
        }

        if (_failFor.ContainsKey(message.ToAddress))
        {
            throw new HttpRequestException($"{FailureText} {message.ToAddress}");
        }

        _sent.Enqueue(message);
    }

    private sealed class Gate
    {
        public TaskCompletionSource Arrived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Open { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>Todo lo que se loguea, ya formateado y con la excepción, en memoria: la prueba de que el token no llega a ningún log necesita
/// ver hasta lo más verboso (el host se arma con el log en <c>Trace</c>).</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Capturing(categoryName, Entries);

    public void Dispose()
    {
    }

    private sealed class Capturing(string category, ConcurrentQueue<string> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            entries.Enqueue($"{category} {formatter(state, exception)} {state} {exception}");
    }
}
