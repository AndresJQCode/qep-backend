using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Identity.Application;
using Modules.Identity.Infrastructure;

namespace Modules.Identity.UnitTests;

/// <summary>
/// Sin <c>Terms:CurrentVersion</c> (o con el token del pipeline sin resolver) la API arranca igual, pero queda una
/// advertencia: el alta de distribuidores falla cerrado.
/// </summary>
public sealed class TermsVersionStartupWarningTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task WithoutAVersionStartupWarnsThatSignUpFailsClosed(string? configured)
    {
        var entry = Assert.Single(await StartAsync(configured));

        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Terms:CurrentVersion", entry.Message, StringComparison.Ordinal);
        Assert.Contains("identity.terms.unavailable", entry.Message, StringComparison.Ordinal);
        Assert.Equal(4112, entry.EventId.Id);
    }

    [Fact]
    public async Task AnUnresolvedPipelineTokenWarnsWithTheToken()
    {
        var entry = Assert.Single(await StartAsync(" #{TERMS_CURRENT_VERSION}# "));

        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Terms:CurrentVersion", entry.Message, StringComparison.Ordinal);
        Assert.Contains("#{TERMS_CURRENT_VERSION}#", entry.Message, StringComparison.Ordinal);
        Assert.Contains("pipeline", entry.Message, StringComparison.Ordinal);
        Assert.Contains("identity.terms.unavailable", entry.Message, StringComparison.Ordinal);
        Assert.Equal(4113, entry.EventId.Id);
    }

    [Theory]
    [InlineData("2026-11")]
    [InlineData(" 2026-11 ")]
    public async Task NoWarningWithARealVersion(string configured) =>
        Assert.Empty(await StartAsync(configured));

    private static async Task<List<(LogLevel Level, EventId EventId, string Message)>> StartAsync(string? configured)
    {
        var logger = new RecordingLogger<TermsVersionStartupWarning>();
        var warning = new TermsVersionStartupWarning(
            Options.Create(new TermsOptions { CurrentVersion = configured }), logger);

        await warning.StartAsync(TestContext.Current.CancellationToken);

        return logger.Entries;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, formatter(state, exception)));
    }
}
