using BuildingBlocks.Application;
using Modules.Authorization.Application;
using Modules.Authorization.Domain;
using Modules.Tenancy.Domain;

namespace Modules.Authorization.UnitTests;

public sealed class TenantRoleSeederTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private static readonly RoleTemplate Sales = new(
        "ventas", "Ventas", "Vende.", ["catalog.product.read", "customers.customer.read"]);

    private static readonly RoleTemplate Warehouse = new(
        "bodega", "Bodega", "Despacha.", ["catalog.product.read"]);

    // Spec 2026-11-28 (plantillas de rol de bodega): una plantilla con módulo se siembra al prenderlo, no en el alta.
    private static readonly RoleTemplate WmsDesk = new(
        "wms_desk", "Escritorio WMS", "Reparte.", ["wms.document.read"], TenantModuleKeys.Wms);

    private sealed class Store : ITenantRoleSeedStore
    {
        public HashSet<Guid> Seeded { get; } = [];

        public List<string> ExistingKeys { get; } = [];

        public List<(Guid TenantId, IReadOnlyCollection<Role> Roles, DateTimeOffset SeededAt)> Saves { get; } = [];

        public HashSet<(Guid TenantId, string TemplateKey)> TemplateMarks { get; } = [];

        public List<(Guid TenantId, IReadOnlyCollection<Role> Roles, IReadOnlyCollection<string> TemplateKeys, DateTimeOffset SeededAt)>
            TemplateSaves { get; } = [];

        public bool SaveResult { get; init; } = true;

        public (Guid TenantId, Exception Error)? Failure { get; init; }

        public Task<bool> IsSeededAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(Seeded.Contains(tenantId));

        public Task<IReadOnlySet<Guid>> SeededTenantIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(Seeded.ToHashSet());

        public Task<IReadOnlyCollection<string>> RoleKeysAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>>(ExistingKeys.ToArray());

        public Task<IReadOnlySet<string>> TemplateMarksAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<string>>(
                TemplateMarks.Where(mark => mark.TenantId == tenantId).Select(mark => mark.TemplateKey).ToHashSet());

        public Task<IReadOnlySet<Guid>> TenantsMarkedForTemplateAsync(string templateKey, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(
                TemplateMarks.Where(mark => mark.TemplateKey == templateKey).Select(mark => mark.TenantId).ToHashSet());

        public Task<bool> TrySaveTemplatesAsync(
            Guid tenantId,
            IReadOnlyCollection<Role> roles,
            IReadOnlyCollection<string> templateKeys,
            DateTimeOffset seededAt,
            CancellationToken cancellationToken)
        {
            TemplateSaves.Add((tenantId, roles, templateKeys, seededAt));
            return Task.FromResult(SaveResult);
        }

        public Task<bool> TrySaveAsync(
            Guid tenantId,
            IReadOnlyCollection<Role> roles,
            DateTimeOffset seededAt,
            CancellationToken cancellationToken)
        {
            if (Failure is { } failure && failure.TenantId == tenantId)
            {
                return Task.FromException<bool>(failure.Error);
            }

            Saves.Add((tenantId, roles, seededAt));
            return Task.FromResult(SaveResult);
        }
    }

    private sealed class Tenants(params Guid[] ids) : IStartupSeedTenantSource
    {
        public List<Guid> WithWms { get; } = [];

        public Task<IReadOnlyCollection<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>>(ids);

        public Task<IReadOnlyCollection<Guid>> ListTenantIdsWithModuleAsync(
            TenantModuleKey moduleKey,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>>(moduleKey == TenantModuleKeys.Wms ? WithWms.ToArray() : []);
    }

    private sealed class StubClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private static TenantRoleSeeder Seeder(Store store, params Guid[] tenantIds) =>
        new([Sales, Warehouse], store, new Tenants(tenantIds), new StubClock());

    private static TenantRoleSeeder ModuleSeeder(Store store, Tenants? tenants = null) =>
        new([Sales, WmsDesk], store, tenants ?? new Tenants(), new StubClock());

    [Fact]
    public async Task AnUnseededTenantGetsEveryTemplateAndTheMarker()
    {
        var store = new Store();

        var seeded = await Seeder(store).SeedAsync(Tenant, TestContext.Current.CancellationToken);

        Assert.True(seeded);
        var save = Assert.Single(store.Saves);
        Assert.Equal(Tenant, save.TenantId);
        Assert.Equal(Now, save.SeededAt);
        Assert.Equal(2, save.Roles.Count);
        foreach (var template in new[] { Sales, Warehouse })
        {
            var role = Assert.Single(save.Roles, role => role.Key == template.Key);
            Assert.Equal(Tenant, role.TenantId);
            Assert.Equal(template.DisplayName, role.DisplayName);
            Assert.Equal(template.Description, role.Description);
            Assert.Equal(
                template.Permissions.Order(StringComparer.Ordinal),
                role.Permissions.Order(StringComparer.Ordinal));
            Assert.Equal(Now, role.CreatedAt);
        }
    }

    [Fact]
    public async Task AnExistingKeyIsNotRecreated()
    {
        var store = new Store();
        store.ExistingKeys.Add(Sales.Key);

        await Seeder(store).SeedAsync(Tenant, TestContext.Current.CancellationToken);

        var save = Assert.Single(store.Saves);
        Assert.Equal(Warehouse.Key, Assert.Single(save.Roles).Key);
    }

    [Fact]
    public async Task ATenantWithEveryKeyStillGetsTheMarker()
    {
        // Sin la marca, un rol que el tenant borre mañana volvería en el siguiente arranque.
        var store = new Store();
        store.ExistingKeys.AddRange([Sales.Key, Warehouse.Key]);

        var seeded = await Seeder(store).SeedAsync(Tenant, TestContext.Current.CancellationToken);

        Assert.True(seeded);
        Assert.Empty(Assert.Single(store.Saves).Roles);
    }

    [Fact]
    public async Task ASeededTenantIsLeftAlone()
    {
        var store = new Store();
        store.Seeded.Add(Tenant);

        var seeded = await Seeder(store).SeedAsync(Tenant, TestContext.Current.CancellationToken);

        Assert.False(seeded);
        Assert.Empty(store.Saves);
    }

    [Fact]
    public async Task ALostRaceCountsAsAlreadySeeded()
    {
        var store = new Store { SaveResult = false };

        var seeded = await Seeder(store).SeedAsync(Tenant, TestContext.Current.CancellationToken);

        Assert.False(seeded);
    }

    [Fact]
    public async Task SeedMissingSeedsOnlyTenantsWithoutMarker()
    {
        var (a, b, c) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var store = new Store();
        store.Seeded.Add(b);

        var count = await Seeder(store, a, b, c).SeedMissingAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, count);
        Assert.Equal([a, c], store.Saves.Select(save => save.TenantId));
    }

    [Fact]
    public async Task SeedMissingPropagatesAFailure()
    {
        // Al arrancar, atender sin los roles dejaría miembros sin permisos y sin error: la falla tiene que subir.
        var a = Guid.CreateVersion7();
        var failure = new InvalidOperationException("The database is down.");
        var store = new Store { Failure = (a, failure) };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Seeder(store, a).SeedMissingAsync(TestContext.Current.CancellationToken));

        Assert.Same(failure, error);
    }

    [Fact]
    public async Task AModuleTemplateIsSeededWhenItsModuleIsActivated()
    {
        var store = new Store();

        var seeded = await ModuleSeeder(store).SeedModuleTemplatesAsync(
            Tenant, [TenantModuleKeys.Wms], TestContext.Current.CancellationToken);

        Assert.True(seeded);
        var save = Assert.Single(store.TemplateSaves);
        Assert.Equal((Tenant, Now), (save.TenantId, save.SeededAt));
        Assert.Equal([WmsDesk.Key], save.TemplateKeys);
        var role = Assert.Single(save.Roles);
        Assert.Equal((Tenant, WmsDesk.Key, WmsDesk.DisplayName, WmsDesk.Description, Now),
            (role.TenantId, role.Key, role.DisplayName, role.Description, role.CreatedAt));
        Assert.Equal(WmsDesk.Permissions, role.Permissions);
        Assert.Empty(store.Saves);
    }

    [Fact]
    public async Task AModuleTemplateIsNotSeededAtBirthOrByTheGeneralSeed()
    {
        var store = new Store();

        await ModuleSeeder(store).SeedAsync(Tenant, TestContext.Current.CancellationToken);

        var save = Assert.Single(store.Saves);
        Assert.Equal(Sales.Key, Assert.Single(save.Roles).Key);
        Assert.Empty(store.TemplateSaves);
    }

    [Fact]
    public async Task AnExistingRoleWithTheTemplateKeyIsNeitherOverwrittenNorDuplicatedAndGetsTheMarker()
    {
        var store = new Store();
        store.ExistingKeys.Add(WmsDesk.Key);

        var seeded = await ModuleSeeder(store).SeedModuleTemplatesAsync(
            Tenant, [TenantModuleKeys.Wms], TestContext.Current.CancellationToken);

        Assert.True(seeded);
        var save = Assert.Single(store.TemplateSaves);
        Assert.Empty(save.Roles);
        Assert.Equal([WmsDesk.Key], save.TemplateKeys);
    }

    [Fact]
    public async Task AnEditedRoleKeepsItsPermissionsWhenTheModuleIsActivated()
    {
        // Editado o no, el rol existente es del tenant: la siembra nunca escribe un rol con una clave que ya tiene.
        var store = new Store();
        store.ExistingKeys.AddRange([WmsDesk.Key, Sales.Key]);

        await ModuleSeeder(store).SeedModuleTemplatesAsync(
            Tenant, [TenantModuleKeys.Wms], TestContext.Current.CancellationToken);

        Assert.DoesNotContain(store.TemplateSaves.SelectMany(save => save.Roles), role => role.Key == WmsDesk.Key);
        Assert.Empty(store.Saves);
    }

    [Fact]
    public async Task ADeletedModuleRoleIsNotRevivedWhenTheModuleIsTurnedOffAndOn()
    {
        // La marca queda aunque el tenant borre el rol: apagar y volver a prender el módulo no lo recrea.
        var store = new Store();
        store.TemplateMarks.Add((Tenant, WmsDesk.Key));

        var seeded = await ModuleSeeder(store).SeedModuleTemplatesAsync(
            Tenant, [TenantModuleKeys.Wms], TestContext.Current.CancellationToken);

        Assert.False(seeded);
        Assert.Empty(store.TemplateSaves);
    }

    [Fact]
    public async Task ActivatingAnUnrelatedModuleSeedsNothing()
    {
        var store = new Store();

        var seeded = await ModuleSeeder(store).SeedModuleTemplatesAsync(
            Tenant, [TenantModuleKeys.Pos, TenantModuleKeys.Catalog], TestContext.Current.CancellationToken);

        Assert.False(seeded);
        Assert.Empty(store.TemplateSaves);
        Assert.Empty(store.Saves);
    }

    [Fact]
    public async Task ALostRaceOnAModuleTemplateCountsAsAlreadySeeded()
    {
        var store = new Store { SaveResult = false };

        var seeded = await ModuleSeeder(store).SeedModuleTemplatesAsync(
            Tenant, [TenantModuleKeys.Wms], TestContext.Current.CancellationToken);

        Assert.False(seeded);
    }

    [Fact]
    public async Task StartupRepairSeedsOnlyTenantsWithTheModuleActiveAndNoTemplateMark()
    {
        var (withWms, marked, withoutWms) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var store = new Store();
        store.Seeded.Add(withWms);
        store.Seeded.Add(marked);
        store.Seeded.Add(withoutWms);
        store.TemplateMarks.Add((marked, WmsDesk.Key));
        var tenants = new Tenants(withWms, marked, withoutWms);
        tenants.WithWms.AddRange([withWms, marked]);

        var count = await ModuleSeeder(store, tenants).SeedMissingAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        Assert.Equal(withWms, Assert.Single(store.TemplateSaves).TenantId);
        Assert.Empty(store.Saves);
    }
}
