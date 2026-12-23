using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Qep.Tests.Shared;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// La sonda «listo es responder desde el host», contra un <see cref="TcpListener"/> local que hace de puerto publicado:
/// una respuesta RESP (<c>+</c> o <c>-</c>) cuenta como lista; un connect rechazado o una conexión aceptada sin respuesta
/// (el proxy de Docker Desktop sin contenedor detrás) no.
/// </summary>
public sealed class ValkeyStartupHostReadyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Un servidor que acepta conexiones y le pasa cada una a <paramref name="handle"/>, hasta que se suelta.</summary>
    private sealed class FakePort : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly List<Task> _handlers = [];

        public FakePort(Func<TcpClient, CancellationToken, Task> handle)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(async () =>
            {
                try
                {
                    while (!_stop.IsCancellationRequested)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        var handler = Task.Run(async () =>
                        {
                            try
                            {
                                await handle(client, _stop.Token);
                            }
                            catch
                            {
                                // Una prueba que corta la conexión no debe tumbar el servidor falso.
                            }
                            finally
                            {
                                client.Dispose();
                            }
                        });
                        lock (_handlers)
                        {
                            _handlers.Add(handler);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Se soltó el servidor.
                }
            });
        }

        public int Port { get; }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _loop;
            Task[] pending;
            lock (_handlers)
            {
                pending = [.. _handlers];
            }

            await Task.WhenAll(pending);
            _stop.Dispose();
        }
    }

    private static async Task ReplyAsync(TcpClient client, string reply)
    {
        var stream = client.GetStream();
        var buffer = new byte[64];
        _ = await stream.ReadAsync(buffer);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
        await stream.FlushAsync();
    }

    [Fact]
    public async Task APortThatAnswersPongIsReady()
    {
        await using var port = new FakePort((client, _) => ReplyAsync(client, "+PONG\r\n"));

        await ValkeyStartup.WaitHostReadyAsync("127.0.0.1", port.Port, TimeSpan.FromSeconds(2), Ct);
    }

    [Fact]
    public async Task APortThatAnswersAnErrorIsAlsoReady()
    {
        // Valkey con «user default off» responde NOAUTH al PING sin usuario: escucha, así que está listo.
        await using var port = new FakePort((client, _) => ReplyAsync(client, "-NOAUTH Authentication required.\r\n"));

        await ValkeyStartup.WaitHostReadyAsync("127.0.0.1", port.Port, TimeSpan.FromSeconds(2), Ct);
    }

    [Fact]
    public async Task APortThatAcceptsButNeverAnswersIsNotReady()
    {
        // El proxy de Docker Desktop acepta el connect antes de llegar al contenedor: aceptar no prueba nada.
        await using var port = new FakePort(async (_, token) => await Task.Delay(TimeSpan.FromSeconds(10), token));
        var timeout = TimeSpan.FromSeconds(1);
        var clock = Stopwatch.StartNew();

        var ex = await Assert.ThrowsAsync<TimeoutException>(() =>
            ValkeyStartup.WaitHostReadyAsync("127.0.0.1", port.Port, timeout, Ct));

        clock.Stop();
        Assert.Contains($"127.0.0.1:{port.Port.ToString(CultureInfo.InvariantCulture)}", ex.Message, StringComparison.Ordinal);
        Assert.True(clock.Elapsed >= timeout, $"Terminó antes del tope: {clock.Elapsed}.");
        Assert.True(clock.Elapsed < timeout + TimeSpan.FromSeconds(2), $"Tardó demasiado en rendirse: {clock.Elapsed}.");
    }

    [Fact]
    public async Task APortWithNobodyListeningIsNotReady()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var ex = await Assert.ThrowsAsync<TimeoutException>(() =>
            ValkeyStartup.WaitHostReadyAsync("127.0.0.1", closedPort, TimeSpan.FromSeconds(1), Ct));

        Assert.Contains($"127.0.0.1:{closedPort.ToString(CultureInfo.InvariantCulture)}", ex.Message, StringComparison.Ordinal);
        // Un connect rechazado falla como SocketException en Linux y macOS; en Windows el rechazo de loopback tarda más que el tope
        // de un intento de la sonda y el último error es TimeoutException. Lo que importa es que el mensaje traiga el de la sonda.
        Assert.Matches(@"Último error de la sonda: (SocketException|TimeoutException):", ex.Message);
    }

    [Fact]
    public async Task APortThatStartsAnsweringLateIsReadyWhenItAnswers()
    {
        var started = Stopwatch.StartNew();
        await using var port = new FakePort((client, _) =>
            started.ElapsedMilliseconds < 500 ? Task.CompletedTask : ReplyAsync(client, "+PONG\r\n"));

        await ValkeyStartup.WaitHostReadyAsync("127.0.0.1", port.Port, TimeSpan.FromSeconds(3), Ct);

        Assert.True(started.ElapsedMilliseconds >= 500, "Respondió antes de que el puerto empezara a contestar.");
    }
}
