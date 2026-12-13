using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Identity.Infrastructure.Messaging;

namespace Modules.Identity.IntegrationTests;

/// <summary>
/// Las curvas de reintento de los dos consumidores de Identity (spec 2026-10-02), escritas acá a mano. No levanta host ni base: sólo
/// construye cada worker. Vive en este proyecto porque los workers son internos y es el que los ve.
/// </summary>
public sealed class IdentityWorkerRetryCurveTests
{
    [Fact]
    public void TheWorkersKeepTheirRetryCurves()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        // El constructor sólo guarda el timbre y la caché: no se ejecuta nada de ellos.
        using var orphan = new OrphanUserCleanupWorker(
            null!, scopeFactory, NullLogger<OrphanUserCleanupWorker>.Instance);
        using var revocation = new SessionRevocationWorker(
            null!, scopeFactory, null!, NullLogger<SessionRevocationWorker>.Instance);

        Assert.Equal(
            [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)],
            orphan.Claims.Leases);
        Assert.Equal(
            [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)],
            revocation.Claims.Leases);
    }
}
