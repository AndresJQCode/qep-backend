using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Qep.Testing;

/// <summary>
/// Los ayudantes de las pruebas que registran la eliminación de una empresa (spec 2026-12-09 §2.5 y §2.6), una sola vez para todos los
/// <c>*.IntegrationTests</c>. Cada módulo tiene su propio <c>QepApiFactory</c>, así que ninguno recibe la fábrica: reciben lo que usan.
/// </summary>
internal static class TenantDeletionTestSupport
{
    /// <summary>
    /// Saca el worker de la eliminación de empresas del host: una prueba que registra una eliminación
    /// (<see cref="RequestTenantDeletionAsync"/>) compara filas que ese worker purgaría por detrás. Falla si no quita exactamente uno, para
    /// que un renombre del worker no deje la prueba corriendo con él prendido.
    /// </summary>
    public static void RemoveTenantDeletionWorker(IServiceCollection services)
    {
        var workers = services
            .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType?.Name == "TenantDeletionWorker")
            .ToList();
        Assert.Single(workers);
        foreach (var descriptor in workers)
        {
            services.Remove(descriptor);
        }
    }

    /// <summary>
    /// La eliminación de la empresa pedida (<c>Running</c>) por el agregado y la unidad de trabajo de Tenancy del host, no por
    /// <c>INSERT</c>; con <paramref name="completed"/>, ya terminada (<c>Completed</c>), como la deja el procesador.
    /// </summary>
    public static async Task RequestTenantDeletionAsync(IServiceProvider services, Guid tenantId, bool completed = false)
    {
        await using var scope = services.CreateAsyncScope();
        var deletion = TenantDeletion.Request(
            new TenantId(tenantId), "empresa-eliminada", "Empresa eliminada", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        if (completed)
        {
            deletion.Complete(DateTimeOffset.UtcNow, new Dictionary<string, int>());
        }

        scope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(deletion);
        await scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
