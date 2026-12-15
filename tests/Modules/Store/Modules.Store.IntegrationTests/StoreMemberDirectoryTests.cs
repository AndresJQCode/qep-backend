using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Store.Application;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Store.IntegrationTests.StoreApiHarness;

namespace Modules.Store.IntegrationTests;

/// <summary>El puerto de membresías de la tienda sobre Tenancy: quién está activo y quién es el owner. Necesitan Docker.</summary>
public sealed class StoreMemberDirectoryTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);

    [Fact]
    public async Task AnActiveMembershipOfTheTenantIsActive()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        await using var __ = factory;
        var member = await SeedMemberAsync(factory, "ana@test.co", "Ana", "advisor");

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IStoreMemberDirectory>();

        Assert.True(await directory.IsActiveMemberAsync(Tenant, member, TestContext.Current.CancellationToken));
    }

    // Spec 2026-12-13, regla interna: el asesor sin nombre se llama por su correo en los ajustes de la tienda.
    [Fact]
    public async Task NamesOfAMemberWithoutNameFallBackToTheEmail()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        await using var __ = factory;
        var unnamed = await SeedMemberAsync(factory, "sin-nombre@test.co", null, "advisor");
        var named = await SeedMemberAsync(factory, "ana@test.co", "Ana", "advisor");

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IStoreMemberDirectory>();
        var names = await directory.NamesAsync(Tenant, [unnamed, named], TestContext.Current.CancellationToken);

        Assert.Equal("sin-nombre@test.co", names[unnamed]);
        Assert.Equal("Ana", names[named]);
    }

    [Fact]
    public async Task ARemovedMembershipIsNotActive()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        await using var __ = factory;
        var member = await SeedMemberAsync(factory, "ana@test.co", "Ana", "advisor", removed: true);

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IStoreMemberDirectory>();

        Assert.False(await directory.IsActiveMemberAsync(Tenant, member, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AMembershipOfAnotherTenantIsNotActive()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        await using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var member = await SeedMemberAsync(factory, "otro@test.co", "Otro", "advisor", tenantId: OtherTenantId);

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IStoreMemberDirectory>();

        Assert.False(await directory.IsActiveMemberAsync(Tenant, member, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheOwnerMembershipIsTheTenantsOwner()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        await using var __ = factory;

        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IStoreMemberDirectory>();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var expected = (await tenancy.Tenants.AsNoTracking().SingleAsync(
            tenant => tenant.Id == new Modules.Tenancy.Domain.TenantId(Tenant), TestContext.Current.CancellationToken))
            .OwnerMembershipId.Value;

        Assert.Equal(expected, await directory.FindOwnerMembershipIdAsync(Tenant, TestContext.Current.CancellationToken));
    }
}
