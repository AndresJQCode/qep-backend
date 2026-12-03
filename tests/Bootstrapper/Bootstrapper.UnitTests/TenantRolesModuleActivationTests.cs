using Microsoft.Extensions.Logging;
using Modules.Authorization.Application;
using Modules.Tenancy.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-11-28 (plantillas de rol de bodega): prender un módulo en un tenant ya creado siembra las plantillas de ese módulo,
/// y un fallo de esa siembra se registra como <c>Error</c> sin tumbar un cambio de módulos que ya quedó confirmado. La
/// reparación del arranque lo recupera.
/// </summary>
public sealed class TenantRolesModuleActivationTests
{
    [Fact]
    public async Task ActivationSeedsTheModuleTemplatesOfTheTenant()
    {
        var seeder = new RecordingSeeder();
        var tenantId = TenantId.New();
        var activation = new TenantRolesModuleActivation(seeder, new CapturingLogger());

        await activation.OnActivatedAsync(
            tenantId, [TenantModuleKeys.Catalog, TenantModuleKeys.Wms], TestContext.Current.CancellationToken);

        var call = Assert.Single(seeder.Calls);
        Assert.Equal(tenantId.Value, call.TenantId);
        Assert.Equal([TenantModuleKeys.Catalog, TenantModuleKeys.Wms], call.Keys);
    }

    [Fact]
    public async Task TenantRolesModuleActivationLogsAnErrorAndDoesNotThrow()
    {
        var failure = new InvalidOperationException("The database is gone.");
        var logger = new CapturingLogger();
        var tenantId = TenantId.New();
        var activation = new TenantRolesModuleActivation(new RecordingSeeder(failure), logger);

        await activation.OnActivatedAsync(tenantId, [TenantModuleKeys.Wms], TestContext.Current.CancellationToken);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains(tenantId.Value.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Same(failure, entry.Exception);
    }

    private sealed class RecordingSeeder(Exception? failure = null) : ITenantRoleSeeder
    {
        public List<(Guid TenantId, IReadOnlyCollection<TenantModuleKey> Keys)> Calls { get; } = [];

        public Task<bool> SeedModuleTemplatesAsync(
            Guid tenantId,
            IReadOnlyCollection<TenantModuleKey> activatedModules,
            CancellationToken cancellationToken)
        {
            if (failure is not null)
            {
                return Task.FromException<bool>(failure);
            }

            Calls.Add((tenantId, activatedModules));
            return Task.FromResult(true);
        }

        public Task<bool> SeedAsync(Guid tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> SeedMissingAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class CapturingLogger : ILogger<TenantRolesModuleActivation>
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
