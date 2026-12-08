using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>El interruptor y su historial contra Postgres de verdad (spec 2026-12-02 § 5), con las migraciones de Tenancy.</summary>
public sealed class WorkspaceCreationPersistenceTests
{
    private const string AddMemberWorkspaceCreation = "AddMemberWorkspaceCreation";
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // La consola y /settings a la vez, en los dos órdenes: ninguna escritura se pierde, nadie recibe un 412 y la versión la mueve
    // sólo /settings.
    [Fact]
    public async Task TheSwitchAndASettingsSaveDoNotLoseEachOther()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = await SeedTenantAsync(provider);

        // 1. /settings ya cargó el tenant; la consola abre su transacción, escribe y todavía no confirma.
        await using (var settings = provider.CreateAsyncScope())
        await using (var console = provider.CreateAsyncScope())
        {
            var tenant = await settings.ServiceProvider.GetRequiredService<ITenantRepository>().GetAsync(tenantId, Ct);
            Assert.True(tenant!.UpdateIdentity("Nombre nuevo", Now));
            var lockScope = await console.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>()
                .BeginTenantChangeScopeAsync(tenantId, Ct);
            await console.ServiceProvider.GetRequiredService<ITenantWorkspaceCreation>().SetAllowedAsync(tenantId, true, Ct);

            var saving = settings.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
            Assert.NotSame(saving, await Task.WhenAny(saving, Task.Delay(TimeSpan.FromMilliseconds(500), Ct)));
            await lockScope.CommitAsync(Ct);
            await lockScope.DisposeAsync();
            await saving.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }

        Assert.Equal(("Nombre nuevo", true, 2L), await ReadAsync(provider, tenantId));

        // 2. Al revés: /settings guarda entre la lectura y la escritura de la consola.
        await using (var console = provider.CreateAsyncScope())
        {
            var switches = console.ServiceProvider.GetRequiredService<ITenantWorkspaceCreation>();
            Assert.True((await switches.FindAsync(tenantId, Ct))!.Allowed);
            await using (var settings = provider.CreateAsyncScope())
            {
                var tenant = await settings.ServiceProvider.GetRequiredService<ITenantRepository>().GetAsync(tenantId, Ct);
                Assert.True(tenant!.UpdateIdentity("Otro nombre", Now));
                await settings.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
            }

            await switches.SetAllowedAsync(tenantId, false, Ct);
        }

        Assert.Equal(("Otro nombre", false, 3L), await ReadAsync(provider, tenantId));
    }

    [Fact]
    public async Task TheHistoryAcceptsTheNewKindAndStillRejectsAnUnknownOne()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = await SeedTenantAsync(provider);
        await AddChangesAsync(provider, tenantId);

        await using var scope = provider.CreateAsyncScope();
        var change = await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().TenantChanges.AsNoTracking()
            .SingleAsync(value => value.TenantId == tenantId && value.Kind == TenantChangeKind.WorkspaceCreation, Ct);
        Assert.Equal(("inactive", "active"), (change.FromStatus, change.ToStatus));
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        Assert.Equal(
            ["module", "workspaces"],
            await dbContext.Database
                .SqlQuery<string>($"SELECT kind AS \"Value\" FROM tenancy.tenant_changes ORDER BY kind").ToListAsync(Ct));
        // La migración sólo amplía el CHECK: la columna no se toca.
        Assert.Equal(16, await dbContext.Database.SqlQuery<int>(
            $"""
            SELECT character_maximum_length AS "Value" FROM information_schema.columns
            WHERE table_schema = 'tenancy' AND table_name = 'tenant_changes' AND column_name = 'kind'
            """).SingleAsync(Ct));

        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            database, "UPDATE tenancy.tenant_changes SET kind = 'unknown' WHERE kind = 'workspaces'"));
        Assert.Equal("CK_tenant_changes_kind", error.ConstraintName);
    }

    // Una migración nunca borra datos (CLAUDE.md): con historial del interruptor, el Down falla entero y no pierde nada.
    [Fact]
    public async Task DownFailsInsteadOfDeletingTheSwitchHistory()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = await SeedTenantAsync(provider);
        await AddChangesAsync(provider, tenantId);

        await using var context = new TenancyDbContext(new DbContextOptionsBuilder<TenancyDbContext>()
            .UseNpgsql(
                database.GetConnectionString(), npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "platform"))
            .Options);
        var error = await Assert.ThrowsAsync<PostgresException>(
            () => context.GetService<IMigrator>().MigrateAsync(AddMemberWorkspaceCreation, Ct));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(
            ["module", "workspaces"],
            await context.Database
                .SqlQuery<string>($"SELECT kind AS \"Value\" FROM tenancy.tenant_changes ORDER BY kind").ToListAsync(Ct));
    }

    // D-6: cuenta sólo los tenants de los que es dueño, creados después del corte, del más reciente al más antiguo.
    [Fact]
    public async Task TheOwnedCreationsAreThoseOfThatPersonAfterTheCut()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var person = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await SeedOwnedAsync(provider, person, Now.AddHours(-24));
        await SeedOwnedAsync(provider, person, Now.AddHours(-23));
        await SeedOwnedAsync(provider, person, Now.AddHours(-1));
        await SeedOwnedAsync(provider, other, Now.AddHours(-2), member: person);

        await using var scope = provider.CreateAsyncScope();
        Assert.Equal(
            [Now.AddHours(-1), Now.AddHours(-23)],
            await scope.ServiceProvider.GetRequiredService<ITenantWorkspaceCreation>()
                .ListOwnedCreationsSinceAsync(person, Now.AddHours(-24), Ct));
    }

    // Spec 2026-12-08: el doble clic de un alta sin slug se reconoce por la persona y el nombre, dentro de la ventana.
    [Fact]
    public async Task FindRecentOwnedByNameReturnsOnlyAnActiveTenantOfThatPersonWithThatNameAfterTheCut()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var person = Guid.CreateVersion7();
        var expected = await SeedOwnedAsync(provider, person, Now.AddMinutes(-5), displayName: "Mi Tienda");
        await SeedOwnedAsync(provider, person, Now.AddMinutes(-11), displayName: "Mi Tienda");
        await SeedOwnedAsync(provider, person, Now.AddMinutes(-1), displayName: "Otra");
        await SeedOwnedAsync(provider, person, Now.AddMinutes(-1), displayName: "Mi Tienda", suspended: true);
        await SeedOwnedAsync(provider, Guid.CreateVersion7(), Now.AddMinutes(-1), member: person, displayName: "Mi Tienda");

        await using var scope = provider.CreateAsyncScope();
        var creation = scope.ServiceProvider.GetRequiredService<ITenantWorkspaceCreation>();

        Assert.Equal(expected, await creation.FindRecentOwnedByNameAsync(person, "Mi Tienda", Now.AddMinutes(-10), Ct));
        Assert.Null(await creation.FindRecentOwnedByNameAsync(person, "Nadie", Now.AddMinutes(-10), Ct));
    }

    private static async Task<(string Name, bool Allowed, long Version)> ReadAsync(ServiceProvider provider, TenantId tenantId)
    {
        await using var scope = provider.CreateAsyncScope();
        var tenant = await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Tenants.AsNoTracking()
            .SingleAsync(value => value.Id == tenantId, Ct);
        return (tenant.DisplayName, tenant.AllowMemberWorkspaceCreation, tenant.Version);
    }

    private static async Task AddChangesAsync(ServiceProvider provider, TenantId tenantId)
    {
        await using var scope = provider.CreateAsyncScope();
        var changes = scope.ServiceProvider.GetRequiredService<ITenantChangeRepository>();
        changes.Add(TenantChange.ForWorkspaceCreation(tenantId, Guid.CreateVersion7(), TenantModuleStatus.Inactive,
            TenantModuleStatus.Active, ChangeReason.Contract, null, Guid.CreateVersion7(), Now));
        changes.Add(TenantChange.ForModule(tenantId, Guid.CreateVersion7(), TenantModuleKeys.Pos, null,
            TenantModuleStatus.Active, ChangeReason.Courtesy, null, Guid.CreateVersion7(), Now));
        await scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static Task<TenantId> SeedTenantAsync(ServiceProvider provider) =>
        SeedOwnedAsync(provider, Guid.CreateVersion7(), Now);

    private static async Task<TenantId> SeedOwnedAsync(
        ServiceProvider provider, Guid owner, DateTimeOffset createdAt, Guid? member = null,
        string displayName = "Persistence Test", bool suspended = false)
    {
        await using var scope = provider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var membershipId = MembershipId.New();
        var tenant = Tenant.Create(TenantId.New(), $"t-{Guid.NewGuid():N}"[..20], displayName, "es-CO",
            "America/Bogota", "yyyy-MM-dd", membershipId, createdAt);
        if (suspended)
        {
            tenant.Suspend(ChangeReason.Nonpayment, Now);
        }

        dbContext.Tenants.Add(tenant);
        dbContext.Memberships.Add(Membership.CreateActive(
            membershipId, owner, tenant.Id, [Membership.AdminRole], Membership.RegistrationOrigin, createdAt));
        if (member is { } memberId)
        {
            dbContext.Memberships.Add(Membership.CreateActive(
                MembershipId.New(), memberId, tenant.Id, ["advisor"], "console", createdAt));
        }

        await dbContext.SaveChangesAsync(Ct);
        return tenant.Id;
    }

    private static async Task<ServiceProvider> MigratedServicesAsync(TestDatabase database)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:QepDatabase"] = database.GetConnectionString() })
            .Build();
        var services = new ServiceCollection();
        services.AddTenancyInfrastructure(configuration);
        var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.MigrateAsync(Ct);
        return provider;
    }

    private static async Task ExecuteAsync(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
