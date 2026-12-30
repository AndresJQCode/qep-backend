using Microsoft.Extensions.Logging;
using Modules.Quotations.Infrastructure.Messaging;
using Modules.Quotations.Infrastructure.Persistence;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Spec 917 (CA-5): una sola política de reintento para los procesadores de Quotations: la curva, el nivel según el intento y el
/// aviso de un reclamo fallido.
/// </summary>
public sealed class QuotationsRetryPolicyTests
{
    [Theory]
    [InlineData(1, LogLevel.Warning)]
    [InlineData(2, LogLevel.Warning)]
    [InlineData(3, LogLevel.Error)]
    [InlineData(4, LogLevel.Error)]
    public void TheLogLevelFollowsTheAttempt(int attempt, LogLevel level)
    {
        var logger = new LevelLogger();

        QuotationsRetryPolicy.LogOutboxFailure(
            logger, new InvalidOperationException("boom"), Record(), attempt, "the drafts stay as they were");

        Assert.Equal([level], logger.Levels);
    }

    [Fact]
    public void AFailedClaimIsAWarning()
    {
        var logger = new LevelLogger();

        QuotationsRetryPolicy.LogOutboxFailure(
            logger, new InvalidOperationException("The database is down."), Record(), null, "the drafts stay as they were");

        Assert.Equal([LogLevel.Warning], logger.Levels);
    }

    [Fact]
    public void TheDelaysAreFiveSecondsThirtySecondsAndFiveMinutes()
    {
        Assert.Equal(
            [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)],
            QuotationsRetryPolicy.Delays);
    }

    private static QuotationsOutboxMessage Record() => new()
    {
        Id = Guid.CreateVersion7(),
        EventName = "catalog.pricing.changed.v1",
        PayloadJson = "{}",
        CorrelationId = "test",
        OccurredAt = DateTimeOffset.UtcNow,
    };

    /// <summary>Anota el nivel de cada entrada; nada más.</summary>
    private sealed class LevelLogger : ILogger
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Levels.Add(logLevel);
    }
}
