using Npgsql;
using Qep.Testing;

namespace Modules.Loans.IntegrationTests;

/// <summary>
/// El arranque del Postgres de prueba, sin Docker (tarjeta 579): el contenedor que arranca pero cuyo puerto publicado no contesta
/// Postgres (<c>Received unknown response H for SSLRequest</c>) se cambia una vez por uno nuevo, y si el segundo tampoco contesta, la
/// excepción lleva el reporte de los dos intentos. Es lo que la espera de listo de Testcontainers no cubre: corre dentro del
/// contenedor y no pasa por el puerto del host.
/// </summary>
public sealed class MigratedPostgresStartupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeContainer(int number, bool answers)
    {
        public int Number { get; } = number;
        public bool Answers { get; } = answers;
        public bool Disposed { get; set; }
        public string State => $"estado del intento {Number}";
    }

    private static Task<FakeContainer> RunAsync(
        List<FakeContainer> created, Func<int, bool> answersOnAttempt, int attempts, CancellationToken ct,
        Func<FakeContainer, CancellationToken, Task>? verify = null, Func<FakeContainer, CancellationToken, Task>? start = null, Action<string>? report = null) =>
        MigratedPostgres.StartVerifiedAsync(
            create: () =>
            {
                var container = new FakeContainer(created.Count + 1, answersOnAttempt(created.Count + 1));
                created.Add(container);
                return container;
            },
            start: start ?? ((_, _) => Task.CompletedTask),
            verify: verify ?? ((c, _) => c.Answers
                ? Task.CompletedTask
                : throw new NpgsqlException($"Received unknown response H for SSLRequest (intento {c.Number})")),
            describe: c => Task.FromResult(c.State),
            dispose: c =>
            {
                c.Disposed = true;
                return ValueTask.CompletedTask;
            },
            attempts,
            ct,
            report);

    [Fact]
    public async Task AContainerWhosePortDoesNotAnswerPostgresIsReplacedByANewOneAndTheFirstIsReleased()
    {
        var created = new List<FakeContainer>();

        var result = await RunAsync(created, attempt => attempt == 2, attempts: 2, Ct);

        Assert.Equal(2, created.Count);
        Assert.Same(created[1], result);
        Assert.True(created[0].Disposed);
        Assert.False(created[1].Disposed);
    }

    [Fact]
    public async Task AContainerThatAnswersAtTheFirstTryIsKeptWithoutStartingAnother()
    {
        var created = new List<FakeContainer>();

        var result = await RunAsync(created, _ => true, attempts: 2, Ct);

        Assert.Single(created);
        Assert.Same(created[0], result);
        Assert.False(created[0].Disposed);
    }

    [Fact]
    public async Task WhenBothAttemptsFailTheExceptionCarriesTheReportOfBoth()
    {
        var created = new List<FakeContainer>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(created, _ => false, attempts: 2, Ct));

        Assert.Equal(2, created.Count);
        Assert.All(created, c => Assert.True(c.Disposed));
        Assert.Contains("NpgsqlException", ex.Message);
        Assert.Contains("Received unknown response H for SSLRequest (intento 1)", ex.Message);
        Assert.Contains("Received unknown response H for SSLRequest (intento 2)", ex.Message);
        Assert.Contains("estado del intento 1", ex.Message);
        Assert.Contains("estado del intento 2", ex.Message);
        Assert.IsType<NpgsqlException>(ex.InnerException);
    }

    [Fact]
    public async Task ACancelledRunReleasesTheContainerAndDoesNotRetry()
    {
        var created = new List<FakeContainer>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(
            created, _ => true, attempts: 2, cancelled.Token, verify: (_, token) => Task.FromCanceled(token)));

        Assert.Single(created);
        Assert.True(created[0].Disposed);
    }

    [Fact]
    public async Task AFailedAttemptStaysVisibleEvenWhenTheRetryAnswers()
    {
        var created = new List<FakeContainer>();
        var lines = new List<string>();

        var result = await RunAsync(created, attempt => attempt == 2, attempts: 2, Ct, report: lines.Add);

        Assert.Same(created[1], result);
        var line = Assert.Single(lines);
        Assert.StartsWith("[MigratedPostgres]", line);
        Assert.Contains("Received unknown response H for SSLRequest (intento 1)", line);
        Assert.Contains("estado del intento 1", line);
    }

    [Fact]
    public async Task NothingIsReportedWhenTheFirstAttemptAnswers()
    {
        var created = new List<FakeContainer>();
        var lines = new List<string>();

        await RunAsync(created, _ => true, attempts: 2, Ct, report: lines.Add);

        Assert.Empty(lines);
    }

    [Fact]
    public async Task AContainerWhoseStartFailsIsReleasedAndTheFailureIsNotRetried()
    {
        var created = new List<FakeContainer>();

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(
            created, _ => true, attempts: 2, Ct, start: (_, _) => throw new TimeoutException("sin Ready")));

        Assert.Single(created);
        Assert.True(created[0].Disposed);
        Assert.Equal("sin Ready", ex.Message);
    }

    [Fact]
    public async Task AContainerWhoseStartIsCancelledIsReleased()
    {
        var created = new List<FakeContainer>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(
            created, _ => true, attempts: 2, cancelled.Token, start: (_, token) => Task.FromCanceled(token)));

        Assert.Single(created);
        Assert.True(created[0].Disposed);
    }
}
