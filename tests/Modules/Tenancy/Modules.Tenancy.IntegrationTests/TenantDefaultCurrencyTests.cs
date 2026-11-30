using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using QepApiFactory = Modules.Tenancy.IntegrationTests.TenancyApiFactory;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// La moneda del tenant resuelta del host real: el cableado de DI y la lectura desde la base. Un
/// tenant que no existe es <c>tenancy.tenant.not_found</c>, no un default.
/// </summary>
public sealed class TenantDefaultCurrencyTests
{
    [Fact]
    public async Task ReturnsTheStoredCurrencyAndThrowsForAnUnknownTenant()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var tenantId = await SeedTenantAsync(factory, currency: "USD");

        await using var scope = factory.Services.CreateAsyncScope();
        var port = scope.ServiceProvider.GetRequiredService<ITenantDefaultCurrency>();

        Assert.Equal("USD", await port.GetAsync(tenantId, TestContext.Current.CancellationToken));
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            port.GetAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        Assert.Equal("tenancy.tenant.not_found", missing.Code);
    }

    private static async Task<Guid> SeedTenantAsync(QepApiFactory factory, string currency)
    {
        var tenantId = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var tenant = Tenant.Create(
            new TenantId(tenantId),
            "qcode-demo",
            "QCode Demo",
            "es-CO",
            "America/Bogota",
            "yyyy-MM-dd",
            MembershipId.New(),
            DateTimeOffset.UtcNow);
        tenant.UpdateSettings(
            tenant.DisplayName,
            tenant.DefaultCulture,
            tenant.TimeZone,
            tenant.DateFormat,
            currency,
            tenant.NumberFormat,
            tenant.Country,
            tenant.PersonTypeRequirement,
            DateTimeOffset.UtcNow);
        dbContext.Tenants.Add(tenant);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return tenantId;
    }
}
