using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>La tabla <c>purchases.settings</c> (spec 2026-12-03): una fila por tenant, sin fila no hay ajuste y la versión nunca baja de 1.</summary>
public sealed class PurchasesSettingsPersistenceTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task ARowRoundTripsAndTheMigrationCreatesOnlyTheTable()
    {
        var tenant = await NewTenantAsync(Factory);
        var now = new DateTimeOffset(2026, 12, 3, 15, 0, 0, TimeSpan.Zero);

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IPurchasesSettingsRepository>();
            Assert.Null(await repository.FindAsync(tenant.TenantId, Ct));
            Assert.Null(await repository.FindForUpdateAsync(tenant.TenantId, Ct));

            repository.Add(PurchasesSettings.Create(tenant.TenantId, true, now));
            await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IPurchasesSettingsRepository>();
            var read = await repository.FindAsync(tenant.TenantId, Ct);
            Assert.NotNull(read);
            Assert.True(read.AutoConfirmOnSend);
            Assert.Equal(1, read.Version);
            Assert.Equal(now, read.UpdatedAt);

            var tracked = await repository.FindForUpdateAsync(tenant.TenantId, Ct);
            Assert.NotNull(tracked);
            Assert.True(tracked.SetAutoConfirmOnSend(false, now.AddMinutes(1)));
            await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var read = await scope.ServiceProvider.GetRequiredService<IPurchasesSettingsRepository>()
                .FindAsync(tenant.TenantId, Ct);
            Assert.NotNull(read);
            Assert.False(read.AutoConfirmOnSend);
            Assert.Equal(2, read.Version);
        }

        // La tabla trae sus columnas y el CHECK de versión; ni una más.
        var columns = await RowsAsync<string>(
            Factory,
            $"""
            SELECT column_name AS "Value" FROM information_schema.columns
            WHERE table_schema = 'purchases' AND table_name = 'settings' ORDER BY column_name
            """);
        Assert.Equal(["auto_confirm_on_send", "tenant_id", "updated_at", "version"], columns);

        var checks = await RowsAsync<string>(
            Factory,
            $"""
            SELECT pg_get_constraintdef(oid) AS "Value" FROM pg_constraint
            WHERE conrelid = 'purchases.settings'::regclass AND contype = 'c'
            """);
        var check = Assert.Single(checks);
        Assert.Contains("version >= 1", check);
    }
}
