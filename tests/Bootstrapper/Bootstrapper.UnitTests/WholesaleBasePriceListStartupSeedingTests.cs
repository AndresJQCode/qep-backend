using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Authorization.Application;
using Modules.Catalog.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-22 (tarjeta 596): el arranque le crea «Lista base» a todo tenant con <c>wholesale</c> activo y sin marca, y un
/// fallo de un tenant se registra con su id y no frena a los demás.
/// </summary>
public sealed class WholesaleBasePriceListStartupSeedingTests
{
    private static readonly Guid First = Guid.CreateVersion7();
    private static readonly Guid Second = Guid.CreateVersion7();
    private static readonly Guid Marked = Guid.CreateVersion7();

    [Fact]
    public async Task SeedsOnlyTheWholesaleTenantsWithoutTheMark()
    {
        var provisioning = new RecordingProvisioning();

        await Run(provisioning, new CapturingLoggerFactory(), tenants: [Marked, Second], seeded: [Marked], TestContext.Current.CancellationToken);

        Assert.Equal(Second, Assert.Single(provisioning.Calls));
    }

    [Fact]
    public async Task AFailingTenantIsLoggedAndDoesNotStopTheOthers()
    {
        var failure = new InvalidOperationException("The database is gone.");
        var provisioning = new RecordingProvisioning(failing: First, failure);
        var loggers = new CapturingLoggerFactory();

        await Run(provisioning, loggers, tenants: [First, Second], seeded: [], TestContext.Current.CancellationToken);

        Assert.Equal(Second, Assert.Single(provisioning.Calls));
        var entry = Assert.Single(loggers.Entries, entry => entry.Level == LogLevel.Error);
        Assert.Contains(First.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Same(failure, entry.Exception);
    }

    [Fact]
    public async Task ACancellationRequestedByTheCallerPropagates()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var provisioning = new RecordingProvisioning(failing: First, new OperationCanceledException(source.Token));

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Run(provisioning, new CapturingLoggerFactory(), tenants: [First, Second], seeded: [], source.Token));
    }

    [Fact]
    public async Task ATenantWhoseDeletionWasRequestedAfterTheListingIsSkipped()
    {
        var provisioning = new RecordingProvisioning();
        var loggers = new CapturingLoggerFactory();

        await Run(
            provisioning,
            loggers,
            tenants: [First, Second],
            seeded: [],
            TestContext.Current.CancellationToken,
            new FakeTenantDeletionState(First));

        Assert.Equal(Second, Assert.Single(provisioning.Calls));
        Assert.DoesNotContain(loggers.Entries, entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AFailingDeletionCheckIsLoggedAndTheTenantIsNotProvisioned()
    {
        var failure = new InvalidOperationException("The database is gone.");
        var provisioning = new RecordingProvisioning();
        var loggers = new CapturingLoggerFactory();

        await Run(
            provisioning,
            loggers,
            tenants: [First, Second],
            seeded: [],
            TestContext.Current.CancellationToken,
            new ThrowingTenantDeletionState(First, failure));

        Assert.Equal(Second, Assert.Single(provisioning.Calls));
        var entry = Assert.Single(loggers.Entries, entry => entry.Level == LogLevel.Error);
        Assert.Contains(First.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Same(failure, entry.Exception);
    }

    private static Task Run(
        RecordingProvisioning provisioning,
        CapturingLoggerFactory loggers,
        Guid[] tenants,
        Guid[] seeded,
        CancellationToken cancellationToken,
        ITenantDeletionState? deletionState = null) =>
        new ServiceCollection()
            .AddSingleton<IStartupSeedTenantSource>(new FakeTenants(tenants))
            .AddSingleton(deletionState ?? new FakeTenantDeletionState(null))
            .AddSingleton<IBasePriceListSeedStore>(new FakeSeedStore(seeded))
            .AddScoped<IBasePriceListProvisioning>(_ => provisioning)
            .AddSingleton<ILoggerFactory>(loggers)
            .BuildServiceProvider()
            .SeedBasePriceListsAsync(cancellationToken);

    private sealed class FakeTenants(Guid[] ids) : IStartupSeedTenantSource
    {
        public Task<IReadOnlyCollection<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyCollection<Guid>> ListTenantIdsWithModuleAsync(
            TenantModuleKey moduleKey, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>>(moduleKey == TenantModuleKeys.Wholesale ? ids : []);
    }

    private sealed class ThrowingTenantDeletionState(Guid failing, Exception failure) : ITenantDeletionState
    {
        public Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken) =>
            tenantId == failing ? Task.FromException<bool>(failure) : Task.FromResult(false);
    }

    private sealed class FakeSeedStore(Guid[] seeded) : IBasePriceListSeedStore
    {
        public Task<bool> IsSeededAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<Guid>> SeededTenantIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(seeded.ToHashSet());

        public void Add(Guid tenantId, DateTimeOffset seededAt) => throw new NotSupportedException();
    }

    private sealed class RecordingProvisioning(Guid? failing = null, Exception? failure = null) : IBasePriceListProvisioning
    {
        public List<Guid> Calls { get; } = [];

        public Task<Guid?> EnsureBaseListAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Guid?> SeedBaseListOnceAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            if (tenantId == failing)
            {
                return Task.FromException<Guid?>(failure!);
            }

            Calls.Add(tenantId);
            return Task.FromResult<Guid?>(Guid.CreateVersion7());
        }
    }

    private sealed class CapturingLoggerFactory : ILoggerFactory
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => new Logger(Entries);

        public void Dispose()
        {
        }

        private sealed class Logger(List<(LogLevel Level, string Message, Exception? Exception)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                entries.Add((logLevel, formatter(state, exception), exception));
        }
    }
}
