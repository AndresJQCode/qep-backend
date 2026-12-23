using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure;
using Modules.Tenancy.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>Spec 2026-12-08: <c>tenancy.tenant_deletions</c> contra Postgres de verdad.</summary>
public sealed class TenantDeletionPersistenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ADeletionRoundTripsThroughTheTableAndOutlivesTheTenant()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        // Sin fila en tenancy.tenants: la tabla no tiene FK, es el registro que queda cuando la empresa ya no está.
        var tenantId = TenantId.New();
        var requestedBy = Guid.CreateVersion7();
        var added = TenantDeletion.Request(tenantId, "origen-botanico", "Origen Botánico", "pruebas", requestedBy, Now);
        await AddAsync(provider, added);

        await using (var scope = provider.CreateAsyncScope())
        {
            var open = await Repository(scope).FindOpenAsync(tenantId, TestContext.Current.CancellationToken);

            Assert.NotNull(open);
            Assert.Equal(
                (added.Id, "origen-botanico", "Origen Botánico", "pruebas", requestedBy, Now, TenantDeletionStatus.Running, 0),
                (open.Id, open.Slug, open.DisplayName, open.Note, open.RequestedBy, open.RequestedAt, open.Status, open.Attempts));
            open.Complete(Now.AddMinutes(1), new Dictionary<string, int> { ["storage"] = 3 });
            await SaveAsync(scope);
        }

        await using var read = provider.CreateAsyncScope();
        Assert.Null(await Repository(read).FindOpenAsync(tenantId, TestContext.Current.CancellationToken));
        var completed = await read.ServiceProvider.GetRequiredService<TenancyDbContext>().TenantDeletions.AsNoTracking()
            .SingleAsync(value => value.Id == added.Id, TestContext.Current.CancellationToken);
        Assert.Equal((TenantDeletionStatus.Completed, (DateTimeOffset?)Now.AddMinutes(1)), (completed.Status, completed.CompletedAt));
        Assert.Equal(3, completed.PurgedRows!["storage"]);
    }

    // Spec 2026-12-10 §2.4: el registro de la baja ante los proveedores es jsonb, y null mientras no corre.
    [Fact]
    public async Task TheProviderOffboardingRoundTripsAsJsonb()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var cancellationToken = TestContext.Current.CancellationToken;
        var offboarded = Deletion(TenantId.New());
        TenantDeletionProviderEntry[] entries =
        [
            new("whatsapp-cloud", "222", "Failed", "http_500"),
            new("shopify", "tienda-a.myshopify.com", "Done", null),
        ];
        offboarded.RecordProviderOffboarding(entries);
        var pending = Deletion(TenantId.New());
        await AddAsync(provider, offboarded);
        await AddAsync(provider, pending);

        await using var read = provider.CreateAsyncScope();
        var dbContext = read.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var reread = await dbContext.TenantDeletions.AsNoTracking()
            .SingleAsync(value => value.Id == offboarded.Id, cancellationToken);
        Assert.Equal(entries, reread.ProviderOffboarding);
        var notYet = await dbContext.TenantDeletions.AsNoTracking()
            .SingleAsync(value => value.Id == pending.Id, cancellationToken);
        Assert.Null(notYet.ProviderOffboarding);
        var columnType = await dbContext.Database.SqlQuery<string>(
                $"SELECT data_type AS \"Value\" FROM information_schema.columns WHERE table_schema = 'tenancy' AND table_name = 'tenant_deletions' AND column_name = 'provider_offboarding'")
            .SingleAsync(cancellationToken);
        Assert.Equal("jsonb", columnType);
        var nulls = await dbContext.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM tenancy.tenant_deletions WHERE provider_offboarding IS NULL AND id = {pending.Id}")
            .SingleAsync(cancellationToken);
        Assert.Equal(1, nulls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondOpenDeletionOfTheSameTenantIsDeletionInProgress(bool firstFailed)
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = TenantId.New();
        var first = Deletion(tenantId);
        if (firstFailed)
        {
            first.Fail("boom");
        }

        await AddAsync(provider, first);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() => AddAsync(provider, Deletion(tenantId)));

        Assert.Equal("tenancy.tenant.deletion_in_progress", error.Code);
    }

    [Fact]
    public async Task ACompletedDeletionDoesNotBlockANewOne()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = TenantId.New();
        var completed = Deletion(tenantId);
        completed.Complete(Now, new Dictionary<string, int>());
        await AddAsync(provider, completed);
        var open = Deletion(tenantId);

        await AddAsync(provider, open);

        await using var read = provider.CreateAsyncScope();
        var found = await Repository(read).FindOpenAsync(tenantId, TestContext.Current.CancellationToken);
        Assert.Equal(open.Id, found?.Id);
    }

    // El reclamo (attempts, lease_until) lo escribe la cola por SQL: reintentar tiene que soltarlo en la fila.
    [Fact]
    public async Task RetryingAFailedDeletionReleasesTheClaimInTheRow()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = TenantId.New();
        await AddAsync(provider, Deletion(tenantId));
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE tenancy.tenant_deletions SET status = 'Failed', attempts = 3, lease_until = {Now.AddMinutes(5)}, last_error = 'boom' WHERE tenant_id = {tenantId.Value}",
                TestContext.Current.CancellationToken);
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var failed = await Repository(scope).FindOpenAsync(tenantId, TestContext.Current.CancellationToken);
            failed!.Retry();
            await SaveAsync(scope);
        }

        await using var read = provider.CreateAsyncScope();
        var retried = await Repository(read).FindOpenAsync(tenantId, TestContext.Current.CancellationToken);
        Assert.Equal(
            (TenantDeletionStatus.Running, 0, (DateTimeOffset?)null),
            (retried!.Status, retried.Attempts, retried.LeaseUntil));
    }

    [Fact]
    public async Task AClaimHidesTheDeletionUntilItsLeaseExpiresAndAFailedOneLeavesTheQueue()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var deletion = Deletion(TenantId.New());
        await AddAsync(provider, deletion);
        await using var scope = provider.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<ITenantDeletionQueue>();
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.Equal([deletion.Id], await queue.ListPendingAsync(Now, 10, cancellationToken));
        Assert.Equal(1, await queue.TryClaimAsync(deletion.Id, Now, cancellationToken));

        // El primer lease es de 10 min.
        Assert.Empty(await queue.ListPendingAsync(Now.AddMinutes(9), 10, cancellationToken));
        Assert.Equal(2, await queue.TryClaimAsync(deletion.Id, Now.AddMinutes(11), cancellationToken));
        // El segundo, de 15.
        Assert.Empty(await queue.ListPendingAsync(Now.AddMinutes(25), 10, cancellationToken));
        Assert.Equal([deletion.Id], await queue.ListPendingAsync(Now.AddMinutes(27), 10, cancellationToken));

        await queue.MarkFailedAsync(deletion.Id, "TimeoutException: sin respuesta", cancellationToken);

        Assert.Empty(await queue.ListPendingAsync(Now.AddHours(1), 10, cancellationToken));
        Assert.Null(await queue.TryClaimAsync(deletion.Id, Now.AddHours(1), cancellationToken));
        var row = await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().TenantDeletions.AsNoTracking()
            .SingleAsync(value => value.Id == deletion.Id, cancellationToken);
        Assert.Equal(
            (TenantDeletionStatus.Failed, 2, "TimeoutException: sin respuesta"),
            (row.Status, row.Attempts, row.LastError));
    }

    // El lease no se renueva: tiene que ser más largo que la peor purga, o otra réplica la corre en paralelo.
    [Fact]
    public async Task AClaimedDeletionIsNotReclaimedWhileItsFirstLeaseRuns()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var deletion = Deletion(TenantId.New());
        await AddAsync(provider, deletion);
        await using var scope = provider.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<ITenantDeletionQueue>();
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.Equal(1, await queue.TryClaimAsync(deletion.Id, Now, cancellationToken));

        Assert.Null(await queue.TryClaimAsync(deletion.Id, Now.AddMinutes(5), cancellationToken));
        Assert.Equal(2, await queue.TryClaimAsync(deletion.Id, Now.AddMinutes(10).AddSeconds(1), cancellationToken));
    }

    // Tarjeta 720: un solo ganador entre réplicas, y si el proceso muere antes de terminar, la purga vuelve sola.
    [Fact]
    public async Task AnOutboxPurgeIsClaimedOnceUntilItsDelayPasses()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = TenantId.New();
        var deletion = Deletion(tenantId);
        deletion.Complete(Now, new Dictionary<string, int>());
        await AddAsync(provider, deletion);
        // Sin cerrar, o cerrada antes de la tarjeta (columna null), nunca sale.
        await AddAsync(provider, Deletion(TenantId.New()));
        var old = Deletion(TenantId.New());
        old.Complete(Now, new Dictionary<string, int>());
        await AddAsync(provider, old);
        await using var scope = provider.CreateAsyncScope();
        var cancellationToken = TestContext.Current.CancellationToken;
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"UPDATE tenancy.tenant_deletions SET outbox_purge_due_at = NULL WHERE id = {old.Id}", cancellationToken);
        var queue = scope.ServiceProvider.GetRequiredService<ITenantDeletionQueue>();
        var expected = new TenantOutboxPurgeClaim(deletion.Id, tenantId.Value);

        Assert.Empty(await queue.ClaimOutboxPurgesAsync(Now.AddMinutes(14), 10, cancellationToken));
        Assert.Equal([expected], await queue.ClaimOutboxPurgesAsync(Now.AddMinutes(16), 10, cancellationToken));
        Assert.Empty(await queue.ClaimOutboxPurgesAsync(Now.AddMinutes(16), 10, cancellationToken));
        Assert.Equal([expected], await queue.ClaimOutboxPurgesAsync(Now.AddMinutes(32), 10, cancellationToken));
    }

    [Fact]
    public async Task AFinishedOutboxPurgeIsNotClaimedAgain()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var deletion = Deletion(TenantId.New());
        deletion.Complete(Now, new Dictionary<string, int>());
        await AddAsync(provider, deletion);
        await using var scope = provider.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<ITenantDeletionQueue>();
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Single(await queue.ClaimOutboxPurgesAsync(Now.AddMinutes(16), 10, cancellationToken));

        await queue.FinishOutboxPurgeAsync(deletion.Id, cancellationToken);

        Assert.Empty(await queue.ClaimOutboxPurgesAsync(Now.AddDays(1), 10, cancellationToken));
    }

    // Si un arranque cae entre el purgador de Authorization y el cierre, la siembra no puede volver a crear roles.
    [Fact]
    public async Task TheStartupSeedSourceSkipsATenantBeingDeleted()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new TenantModulesApiTests.QepApiFactory(
            database.GetConnectionString(),
            testServices: TenantDeletionTestSupport.RemoveTenantDeletionWorker);
        var (running, _) = await TenantModulesApiTests.RegisterAsync(factory);
        var (failed, _) = await TenantModulesApiTests.RegisterAsync(factory);
        var (untouched, _) = await TenantModulesApiTests.RegisterAsync(factory);
        var module = TenantModuleKey.Parse("developer");
        foreach (var tenantId in new[] { running, failed, untouched })
        {
            await TenantModulesApiTests.EnableAsync(factory, tenantId, module);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = Repository(scope);
        repository.Add(Deletion(new TenantId(running)));
        var broken = Deletion(new TenantId(failed));
        broken.Fail("boom");
        repository.Add(broken);
        await SaveAsync(scope);
        var source = scope.ServiceProvider.GetRequiredService<IStartupSeedTenantSource>();

        var all = await source.ListTenantIdsAsync(TestContext.Current.CancellationToken);
        var withModule = await source.ListTenantIdsWithModuleAsync(module, TestContext.Current.CancellationToken);

        Assert.Equal([untouched], all);
        Assert.Equal([untouched], withModule);
    }

    // Spec 2026-12-09 §2.5: la guarda de los webhooks y de las colas.
    [Fact]
    public async Task TheDeletionStateIsFalseWithoutARequest()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = await SeedTenantAsync(provider);

        Assert.False(await IsDeletionRequestedAsync(provider, tenantId));
    }

    [Fact]
    public async Task TheDeletionStateIsTrueWhileRunningFailedAndAfterCompleted()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var tenantId = await SeedTenantAsync(provider);
        var deletion = Deletion(tenantId);
        await AddAsync(provider, deletion);
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.True(await IsDeletionRequestedAsync(provider, tenantId));

        await using (var scope = provider.CreateAsyncScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<ITenantDeletionQueue>();
            Assert.Equal(1, await queue.TryClaimAsync(deletion.Id, Now, cancellationToken));
            await queue.MarkFailedAsync(deletion.Id, "boom", cancellationToken);
        }

        Assert.True(await IsDeletionRequestedAsync(provider, tenantId));

        await using (var scope = provider.CreateAsyncScope())
        {
            var failed = await Repository(scope).FindAsync(deletion.Id, cancellationToken);
            failed!.Retry();
            failed.Complete(Now.AddMinutes(1), new Dictionary<string, int>());
            var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            dbContext.Tenants.Remove(await dbContext.Tenants.SingleAsync(tenant => tenant.Id == tenantId, cancellationToken));
            await SaveAsync(scope);
        }

        await using (var read = provider.CreateAsyncScope())
        {
            var dbContext = read.ServiceProvider.GetRequiredService<TenancyDbContext>();
            Assert.False(await dbContext.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken));
        }

        Assert.True(await IsDeletionRequestedAsync(provider, tenantId));
    }

    [Fact]
    public async Task TheDeletionStateOfAnotherTenantIsFalse()
    {
        await using var database = await StartEmptyDatabaseAsync();
        await using var provider = await MigratedServicesAsync(database);
        var deleted = await SeedTenantAsync(provider);
        var other = await SeedTenantAsync(provider);
        await AddAsync(provider, Deletion(deleted));

        Assert.False(await IsDeletionRequestedAsync(provider, other));
    }

    private static async Task<bool> IsDeletionRequestedAsync(ServiceProvider provider, TenantId tenantId)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITenantDeletionState>()
            .IsDeletionRequestedAsync(tenantId.Value, TestContext.Current.CancellationToken);
    }

    private static async Task<TenantId> SeedTenantAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var tenant = Tenant.Create(TenantId.New(), $"t-{Guid.NewGuid():N}"[..12], "Persistence Test", "es-CO",
            "America/Bogota", "yyyy-MM-dd", MembershipId.New(), Now);
        dbContext.Tenants.Add(tenant);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return tenant.Id;
    }

    private static TenantDeletion Deletion(TenantId tenantId) =>
        TenantDeletion.Request(tenantId, "origen-botanico", "Origen Botánico", null, Guid.CreateVersion7(), Now);

    private static ITenantDeletionRepository Repository(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>();

    private static Task<int> SaveAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);

    private static async Task AddAsync(ServiceProvider provider, TenantDeletion deletion)
    {
        await using var scope = provider.CreateAsyncScope();
        Repository(scope).Add(deletion);
        await SaveAsync(scope);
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
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.MigrateAsync(TestContext.Current.CancellationToken);
        return provider;
    }
}
