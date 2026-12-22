using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Catalog.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-18 (maestros por defecto), CA-4: el gancho de la lista base sólo actúa al prender Mayorista, y un fallo de la
/// provisión se registra como <c>Error</c> sin tumbar un cambio de módulos que ya quedó confirmado.
/// </summary>
public sealed class WholesaleBasePriceListActivationTests
{
    [Fact]
    public async Task TurningOnWholesaleEnsuresTheBaseListOfTheTenant()
    {
        var provisioning = new RecordingProvisioning();
        var tenantId = TenantId.New();

        await Activation(provisioning, new CapturingLogger()).OnActivatedAsync(
            tenantId, [TenantModuleKeys.Orders, TenantModuleKeys.Wholesale], TestContext.Current.CancellationToken);

        Assert.Equal(tenantId.Value, Assert.Single(provisioning.Calls));
    }

    [Fact]
    public async Task AnActivationWithoutWholesaleDoesNothing()
    {
        var provisioning = new RecordingProvisioning();

        await Activation(provisioning, new CapturingLogger()).OnActivatedAsync(
            TenantId.New(), [TenantModuleKeys.Wms], TestContext.Current.CancellationToken);

        Assert.Empty(provisioning.Calls);
    }

    [Fact]
    public async Task AFailureIsLoggedAsAnErrorAndDoesNotThrow()
    {
        var failure = new InvalidOperationException("The database is gone.");
        var logger = new CapturingLogger();
        var tenantId = TenantId.New();

        await Activation(new RecordingProvisioning(failure), logger).OnActivatedAsync(
            tenantId, [TenantModuleKeys.Wholesale], TestContext.Current.CancellationToken);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains(tenantId.Value.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Same(failure, entry.Exception);
    }

    [Fact]
    public async Task ACancellationRequestedByTheCallerPropagates()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var activation = Activation(new RecordingProvisioning(new OperationCanceledException(source.Token)), new CapturingLogger());

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            activation.OnActivatedAsync(TenantId.New(), [TenantModuleKeys.Wholesale], source.Token));
    }

    private static WholesaleBasePriceListActivation Activation(
        IBasePriceListProvisioning provisioning, ILogger<WholesaleBasePriceListActivation> logger) =>
        new(
            new ServiceCollection()
                .AddSingleton(provisioning)
                .BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>(),
            logger);

    private sealed class RecordingProvisioning(Exception? failure = null) : IBasePriceListProvisioning
    {
        public List<Guid> Calls { get; } = [];

        public Task<Guid?> EnsureBaseListAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            if (failure is not null)
            {
                return Task.FromException<Guid?>(failure);
            }

            Calls.Add(tenantId);
            return Task.FromResult<Guid?>(Guid.CreateVersion7());
        }

        public Task<Guid?> SeedBaseListOnceAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class CapturingLogger : ILogger<WholesaleBasePriceListActivation>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
