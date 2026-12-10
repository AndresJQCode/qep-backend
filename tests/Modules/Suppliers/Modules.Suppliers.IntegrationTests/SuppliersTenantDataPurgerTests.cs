using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Suppliers.Application;
using Modules.Suppliers.Domain;
using Modules.Suppliers.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Suppliers.IntegrationTests.SuppliersApiHarness;

namespace Modules.Suppliers.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.5: el purgador de Proveedores deja sin filas los proveedores de la empresa que se elimina (con sus
/// contactos y cuentas bancarias), no toca los de la otra y, de los proveedores de otra empresa que estaban vinculados a ésta como
/// mayorista, suelta el vínculo sin borrarlos.
/// </summary>
public sealed class SuppliersTenantDataPurgerTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Witness = Guid.Parse(OtherTenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoSupplierRowOfTheTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, SuppliersPermissions.Read, SuppliersPermissions.Manage);
        await CreateSupplierAsync(manager);
        await CreateSupplierAsync(other, tenantId: OtherTenantId);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var connectionString = database.GetConnectionString();
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, Witness, keyWithColumn: true);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, Tenant, keyWithColumn: true);
        Assert.True(before["suppliers.tenant_id"] > 0);

        var purged = await purger.PurgeAsync(Tenant, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, Tenant, keyWithColumn: true), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, Witness, keyWithColumn: true));
        Assert.Equal(0, await purger.PurgeAsync(Tenant, Ct));
        // Los contactos y las cuentas bancarias se fueron con el proveedor (cascada) y los de la otra empresa siguen.
        Assert.Equal(2L, await CountAsync(connectionString, "SELECT count(*) FROM suppliers.supplier_contacts"));
    }

    // El mayorista (Tenant) se elimina: el proveedor que otra empresa tenía vinculado a él sigue, como externo.
    [Fact]
    public async Task ThePurgeUnlinksTheSuppliersOfOtherTenantsWithoutDeletingThem()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, SuppliersPermissions.Read, SuppliersPermissions.Manage);
        var supplierId = await SeedLinkedSupplierAsync(factory, other, linkedTenant: Tenant, inTenant: Witness);
        using var scope = factory.Services.CreateScope();
        var purger = PurgerOf(scope);
        var connectionString = database.GetConnectionString();
        Assert.Equal(1L, await CountAsync(connectionString, $"SELECT count(*) FROM suppliers.suppliers WHERE linked_tenant_id = '{Tenant}'"));

        var purged = await purger.PurgeAsync(Tenant, Ct);

        Assert.Equal(1, purged);
        Assert.Equal(0L, await CountAsync(connectionString, $"SELECT count(*) FROM suppliers.suppliers WHERE linked_tenant_id = '{Tenant}'"));
        var supplier = await scope.ServiceProvider.GetRequiredService<SuppliersDbContext>().Suppliers
            .AsNoTrackingWithIdentityResolution()
            .SingleAsync(row => row.Id == new SupplierId(supplierId), Ct);
        Assert.Null(supplier.LinkedTenantId);
        Assert.Equal(Witness, supplier.TenantId);
        Assert.Equal(2, supplier.Version);
        Assert.Equal(
            1L,
            await CountAsync(
                connectionString,
                "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'platform.audit.recorded.v1' "
                + $"AND payload->>'action' = 'suppliers.supplier.unlinked' AND payload->>'tenantId' = '{Witness}'"));
        Assert.Equal(0, await purger.PurgeAsync(Tenant, Ct));
    }

    private static ITenantDataPurger PurgerOf(IServiceScope scope) =>
        scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "suppliers");

    /// <summary>Un proveedor de <paramref name="inTenant"/> vinculado al mayorista <paramref name="linkedTenant"/>, como lo deja la
    /// aceptación de una invitación (se siembra por el contexto, el formulario no puede vincular).</summary>
    private static async Task<Guid> SeedLinkedSupplierAsync(
        QepApiFactory factory, HttpClient client, Guid linkedTenant, Guid inTenant)
    {
        var cityId = await EnsureCityIdAsync(client);
        await using var scope = factory.Services.CreateAsyncScope();
        var suppliers = scope.ServiceProvider.GetRequiredService<SuppliersDbContext>();
        var supplier = Supplier.CreateLinked(
            inTenant,
            linkedTenant,
            new SupplierWriteData(
                "Origen Botánico SAS", "Origen Botánico SAS", "NIT", "900.123.456-7", "CO", cityId, null, null, null, null, 0,
                null, null, [], []),
            scope.ServiceProvider.GetRequiredService<ISupplierPhoneNormalizer>(),
            DateTimeOffset.UtcNow);
        suppliers.Suppliers.Add(supplier);
        await suppliers.SaveChangesAsync(Ct);
        return supplier.Id.Value;
    }

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

}
