using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using SlugFactory = Modules.Tenancy.IntegrationTests.TenancyApiFactory;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// El tenant por su slug, resuelto del host real (plan Soporte fase 3, F2): el cableado de DI y la lectura desde la base. El puerto
/// recibe el slug ya normalizado y no lo vuelve a normalizar; tampoco mira el estado del tenant.
/// </summary>
public sealed class TenantSlugDirectoryTests
{
    [Fact]
    public async Task FindsByNormalizedSlugAndNullForUnknown()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var tenantId = new TenantId(Guid.CreateVersion7());
        await using (var seed = factory.Services.CreateAsyncScope())
        {
            var dbContext = seed.ServiceProvider.GetRequiredService<TenancyDbContext>();
            dbContext.Tenants.Add(Tenant.Create(
                tenantId, "Mi-Empresa ", "Mi Empresa", "es-CO", "America/Bogota", "yyyy-MM-dd", MembershipId.New(),
                DateTimeOffset.UtcNow));
            await dbContext.SaveChangesAsync(ct);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var port = scope.ServiceProvider.GetRequiredService<ITenantSlugDirectory>();

        Assert.Equal(tenantId, await port.FindIdBySlugAsync("mi-empresa", ct));
        Assert.Null(await port.FindIdBySlugAsync("otra-empresa", ct));
        // Sin normalizar no casa: normalizar es trabajo de quien llama.
        Assert.Null(await port.FindIdBySlugAsync("Mi-Empresa", ct));
    }
}
