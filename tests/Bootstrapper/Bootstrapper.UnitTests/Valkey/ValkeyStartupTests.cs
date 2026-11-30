using Qep.Tests.Shared;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// El arranque del Valkey de prueba, sin Docker: un contenedor que no llega a «Ready to accept connections» se reintenta una
/// vez con uno nuevo, y su log (que Ryuk borra) viaja en la excepción para que la próxima falla deje evidencia.
/// </summary>
public sealed class ValkeyStartupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeContainer(int number, bool starts)
    {
        public int Number { get; } = number;
        public bool Starts { get; } = starts;
        public bool Disposed { get; set; }
        public string Log => $"log del intento {Number}";
    }

    private static Task<FakeContainer> RunAsync(List<FakeContainer> created, Func<int, bool> startsOnAttempt, int attempts, CancellationToken ct) =>
        ValkeyStartup.StartAsync(
            create: () =>
            {
                var container = new FakeContainer(created.Count + 1, startsOnAttempt(created.Count + 1));
                created.Add(container);
                return container;
            },
            start: (c, _) => c.Starts ? Task.CompletedTask : throw new TimeoutException("sin Ready"),
            readLogs: c => Task.FromResult(c.Log),
            dispose: c =>
            {
                c.Disposed = true;
                return ValueTask.CompletedTask;
            },
            attempts,
            ct);

    [Fact]
    public async Task SiElPrimerIntentoFallaReintentaConUnContenedorNuevoYSueltaElPrimero()
    {
        var created = new List<FakeContainer>();

        var result = await RunAsync(created, attempt => attempt == 2, attempts: 2, Ct);

        Assert.Equal(2, created.Count);
        Assert.Same(created[1], result);
        Assert.True(created[0].Disposed);
        Assert.False(created[1].Disposed);
    }

    [Fact]
    public async Task SiArrancaALaPrimeraNoReintenta()
    {
        var created = new List<FakeContainer>();

        var result = await RunAsync(created, _ => true, attempts: 2, Ct);

        Assert.Single(created);
        Assert.Same(created[0], result);
    }

    [Fact]
    public async Task SiTodosLosIntentosFallanElMensajeLlevaElLogDeCadaUno()
    {
        var created = new List<FakeContainer>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(created, _ => false, attempts: 2, Ct));

        Assert.Equal(2, created.Count);
        Assert.All(created, c => Assert.True(c.Disposed));
        Assert.Contains("log del intento 1", ex.Message);
        Assert.Contains("log del intento 2", ex.Message);
        Assert.IsType<TimeoutException>(ex.InnerException);
    }

    [Fact]
    public async Task SiNoSePuedeLeerElLogIgualReintentaYLoDice()
    {
        var created = new List<FakeContainer>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ValkeyStartup.StartAsync(
            create: () =>
            {
                var container = new FakeContainer(created.Count + 1, starts: false);
                created.Add(container);
                return container;
            },
            start: (_, _) => throw new TimeoutException("sin Ready"),
            readLogs: _ => throw new IOException("docker no responde"),
            dispose: _ => ValueTask.CompletedTask,
            attempts: 2,
            Ct));

        Assert.Equal(2, created.Count);
        Assert.Contains("docker no responde", ex.Message);
    }

    [Fact]
    public async Task UnaCancelacionNoSeReintenta()
    {
        var created = new List<FakeContainer>();
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ValkeyStartup.StartAsync(
            create: () =>
            {
                var container = new FakeContainer(created.Count + 1, starts: false);
                created.Add(container);
                return container;
            },
            start: (_, _) =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            },
            readLogs: c => Task.FromResult(c.Log),
            dispose: _ => ValueTask.CompletedTask,
            attempts: 2,
            cts.Token));

        Assert.Single(created);
    }
}
