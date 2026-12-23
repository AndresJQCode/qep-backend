namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 695: el arranque del Postgres de estas pruebas, sin Docker. Un contenedor que no arranca (un <c>initdb</c> con la
/// máquina cargada) se reintenta una vez con uno nuevo, y su log, que se iría con el contenedor, queda en la salida y en la
/// excepción.
/// </summary>
public sealed class PostgresTestServerStartupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeContainer(int number)
    {
        public int Number { get; } = number;
        public bool Disposed { get; set; }
    }

    private static Task<FakeContainer> StartAsync(
        List<FakeContainer> created, List<string> emitted, Func<int, bool> startsOnAttempt) =>
        PostgresTestServer.StartWithRetryAsync(
            create: () =>
            {
                var container = new FakeContainer(created.Count + 1);
                created.Add(container);
                return container;
            },
            start: (c, _) => startsOnAttempt(c.Number) ? Task.CompletedTask : throw new InvalidOperationException("initdb salió con 1"),
            ready: (_, _) => Task.CompletedTask,
            readLogs: c => Task.FromResult($"log del intento {c.Number}"),
            dispose: c =>
            {
                c.Disposed = true;
                return ValueTask.CompletedTask;
            },
            Ct,
            onFailedAttempt: emitted.Add);

    [Fact]
    public async Task AFailedStartIsRetriedOnceWithANewContainerAndLeavesItsLog()
    {
        var created = new List<FakeContainer>();
        var emitted = new List<string>();

        var result = await StartAsync(created, emitted, attempt => attempt == 2);

        Assert.Equal(2, created.Count);
        Assert.Same(created[1], result);
        Assert.True(created[0].Disposed);
        Assert.False(created[1].Disposed);
        var report = Assert.Single(emitted);
        Assert.Contains("Postgres de prueba", report, StringComparison.Ordinal);
        Assert.Contains("initdb salió con 1", report, StringComparison.Ordinal);
        Assert.Contains("log del intento 1", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenBothAttemptsFailTheExceptionCarriesBothLogs()
    {
        var created = new List<FakeContainer>();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(created, [], _ => false));

        Assert.Equal(2, created.Count);
        Assert.All(created, container => Assert.True(container.Disposed));
        Assert.Contains("log del intento 1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("log del intento 2", failure.Message, StringComparison.Ordinal);
    }
}
