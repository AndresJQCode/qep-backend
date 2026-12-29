using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Domain;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>La compuerta de la recepción (spec T3a §12 B1 e I9): enciende con la fila del tenant <b>y</b> el módulo <c>wms</c>; sin fila,
/// apagada. No hay ruta que la encienda en T3a: las pruebas escriben la fila.</summary>
public sealed class ReceivingGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IEnumerable<TenantModuleKey> WithoutWms() => TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Wms);

    private static Task<int> EnableAsync(TestDatabase database) =>
        ExecuteAsync(
            database,
            "INSERT INTO wms.settings (tenant_id, receiving_enabled, version, updated_at) VALUES (@t, true, 1, now())",
            ("t", Guid.Parse(WmsApiHarness.TenantId)));

    private static async Task<bool> IsEnabledAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ReceivingGate>().IsEnabledAsync(Guid.Parse(WmsApiHarness.TenantId), Ct);
    }

    [Fact]
    public async Task WithoutASettingsRowReceivingIsOff()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;

        Assert.False(await IsEnabledAsync(factory));
    }

    [Fact]
    public async Task TheRowOnButTheWmsModuleOffIsOff()
    {
        await using var lease = await RentAsync(WithoutWms());
        var (database, factory) = lease;
        await EnableAsync(database);

        Assert.False(await IsEnabledAsync(factory));
    }

    [Fact]
    public async Task TheRowOnAndTheModuleOnIsOn()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        await EnableAsync(database);

        Assert.True(await IsEnabledAsync(factory));
    }

    [Fact]
    public async Task ARowThatIsOffKeepsReceivingOff()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        await ExecuteAsync(
            database,
            "INSERT INTO wms.settings (tenant_id, receiving_enabled, version, updated_at) VALUES (@t, false, 1, now())",
            ("t", Guid.Parse(WmsApiHarness.TenantId)));

        Assert.False(await IsEnabledAsync(factory));
    }

    [Fact]
    public async Task EnsuringWhileOffIsReceivingDisabled()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        await using var scope = factory.Services.CreateAsyncScope();
        var gate = scope.ServiceProvider.GetRequiredService<ReceivingGate>();

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => gate.EnsureEnabledAsync(Guid.Parse(WmsApiHarness.TenantId), Ct));

        Assert.Equal(WmsErrorCodes.InboundReceivingDisabled, error.Code);
        await EnableAsync(database);
        await using var again = factory.Services.CreateAsyncScope();
        await again.ServiceProvider.GetRequiredService<ReceivingGate>().EnsureEnabledAsync(Guid.Parse(WmsApiHarness.TenantId), Ct);
    }
}
