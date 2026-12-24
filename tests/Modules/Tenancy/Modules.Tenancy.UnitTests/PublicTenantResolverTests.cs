using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Del slug de una página pública a la empresa que se atiende (spec 2026-12-23, tarjeta 662): sólo una empresa activa con el módulo
/// prendido, y sin contar por qué no a las demás.</summary>
public sealed class PublicTenantResolverTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");

    private static PublicTenantResolver Resolver(TenantStatus? status = TenantStatus.Active, TenantModuleSet? modules = null, bool noRow = false) =>
        new(new SlugDirectory(), new Directory(status), new FixedTenantModules(noRow ? null : modules ?? TenantModuleSet.FromStored(TenantModuleKeys.All)));

    [Fact]
    public async Task AnActiveTenantWithTheModuleIsServed()
    {
        var served = await Resolver().FindServedAsync(" ACME ", TenantModuleKeys.Projects, CancellationToken.None);

        Assert.Equal(new ServedPublicTenant(Tenant, "acme", "Acme S.A.S."), served);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ab")]
    [InlineData("otra-empresa")]
    [InlineData("a-slug-that-is-much-longer-than-the-limit-of-tenancy-allows-to-have-because-it-goes-on-and-on")]
    public async Task AnythingElseIsNotServed(string? slug) =>
        Assert.Null(await Resolver().FindServedAsync(slug, TenantModuleKeys.Projects, CancellationToken.None));

    [Fact]
    public async Task ATenantThatCannotBeServedIsNotServed()
    {
        var resolvers = new[]
        {
            Resolver(TenantStatus.Suspended),
            Resolver(status: null),
            Resolver(noRow: true),
            Resolver(modules: TenantModuleSet.Empty),
        };

        foreach (var resolver in resolvers)
        {
            Assert.Null(await resolver.FindServedAsync("acme", TenantModuleKeys.Projects, CancellationToken.None));
        }
    }

    private sealed class SlugDirectory : ITenantSlugDirectory
    {
        public Task<TenantId?> FindIdBySlugAsync(string normalizedSlug, CancellationToken cancellationToken) =>
            Task.FromResult(normalizedSlug == "acme" ? new TenantId(Tenant) : (TenantId?)null);
    }

    private sealed class Directory(TenantStatus? status) : ITenantDirectory
    {
        public Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("Acme S.A.S.");

        public Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken) => Task.FromResult(status);

        public Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
