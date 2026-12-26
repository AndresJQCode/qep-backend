using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Modules.Authorization.Infrastructure.Persistence;
using Npgsql;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// La migración de datos de los permisos de pedidos (spec 2026-09-14). Los roles de fábrica viven
/// en código; los custom guardan sus códigos en <c>authorization.roles.permissions</c> (text[]), y
/// sin esto perderían el acceso sin error. Migra sólo Authorization, hasta una migración puntual,
/// con <see cref="IMigrator"/>: el host de pruebas migra todo a la última al arrancar.
/// </summary>
public sealed class AuthorizationPermissionsMigrationTests
{
    private const string InitialAuthorization = "20260828234451_InitialAuthorization";
    private const string RoleId = "01900000-0000-7000-8000-00000000d001";

    private const string LegacyRoleSql = $"""
        INSERT INTO "authorization".roles (
            id, tenant_id, key, display_name, description, version, created_at, updated_at, permissions)
        VALUES (
            '{RoleId}', '01900000-0000-7000-8000-00000000d002', 'facturacion-junior', 'Facturación junior', '',
            1, now(), now(),
            ARRAY['catalog.product.read', 'quotations.sale.read', 'quotations.sale.manage', 'reporting.sales.read']);
        """;

    [Fact]
    public async Task ACustomRoleWithTheOldCodesEndsWithTheOrderCodes()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(InitialAuthorization, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, LegacyRoleSql);

        await migrator.MigrateAsync(
            MigrationId(context, "_RenamePermissionsToOrders"), TestContext.Current.CancellationToken);

        // array_replace conserva la posición: el orden de la lista no cambia.
        Assert.Equal(
            ["catalog.product.read", "quotations.order.read", "quotations.order.manage", "reporting.orders.read"],
            await PermissionsAsync(connectionString));
    }

    [Fact]
    public async Task RevertingPutsTheOldCodesBack()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(InitialAuthorization, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, LegacyRoleSql);
        await migrator.MigrateAsync(
            MigrationId(context, "_RenamePermissionsToOrders"), TestContext.Current.CancellationToken);

        await migrator.MigrateAsync(InitialAuthorization, TestContext.Current.CancellationToken);

        Assert.Equal(
            ["catalog.product.read", "quotations.sale.read", "quotations.sale.manage", "reporting.sales.read"],
            await PermissionsAsync(connectionString));
    }

    // Spec 2026-12-15 (facturación electrónica), CA-1: cada rol que tiene el permiso de Siigo recibe el equivalente de Invoicing, para
    // que nadie pierda acceso con el frontend nuevo. Los roles de fábrica de cada tenant también son filas, y entran por el mismo UPDATE.
    private const string BeforeInvoicing = "20261128163825_AddRoleTemplateSeeds";
    private const string SiigoRoleId = "01900000-0000-7000-8000-00000000d101";
    private const string PlainRoleId = "01900000-0000-7000-8000-00000000d102";
    private const string AlreadyGrantedRoleId = "01900000-0000-7000-8000-00000000d103";
    private const string OnlyCallsRoleId = "01900000-0000-7000-8000-00000000d104";

    private const string InvoicingRolesSql = $"""
        INSERT INTO "authorization".roles (
            id, tenant_id, key, display_name, description, version, created_at, updated_at, permissions)
        VALUES
            ('{SiigoRoleId}', '01900000-0000-7000-8000-00000000d002', 'facturacion', 'Facturación', '', 1, now(), now(),
             ARRAY['catalog.product.read', 'siigo.invoice.issue', 'siigo.settings.manage']),
            ('{PlainRoleId}', '01900000-0000-7000-8000-00000000d002', 'ventas', 'Ventas', '', 1, now(), now(),
             ARRAY['catalog.product.read', 'quotations.order.read']),
            ('{AlreadyGrantedRoleId}', '01900000-0000-7000-8000-00000000d002', 'mixto', 'Mixto', '', 1, now(), now(),
             ARRAY['siigo.invoice.issue', 'invoicing.invoice.issue']),
            ('{OnlyCallsRoleId}', '01900000-0000-7000-8000-00000000d002', 'soporte', 'Soporte', '', 1, now(), now(),
             ARRAY['siigo.calls.read']);
        """;

    [Fact]
    public async Task ARoleWithSiigoPermissionsAlsoGetsTheInvoicingOnes()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeInvoicing, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, InvoicingRolesSql);

        await migrator.MigrateAsync(
            MigrationId(context, "_GrantInvoicingPermissions"), TestContext.Current.CancellationToken);

        // Sólo agrega al final y conserva los anteriores en su orden; cada código se agrega junto a su equivalente de Siigo.
        Assert.Equal(
            ["catalog.product.read", "siigo.invoice.issue", "siigo.settings.manage", "invoicing.invoice.issue", "invoicing.settings.manage"],
            await PermissionsOfAsync(connectionString, SiigoRoleId));
        // Un rol sin siigo.* no cambia.
        Assert.Equal(
            ["catalog.product.read", "quotations.order.read"],
            await PermissionsOfAsync(connectionString, PlainRoleId));
        // Un rol que ya tenía invoicing.invoice.issue no lo duplica.
        Assert.Equal(
            ["siigo.invoice.issue", "invoicing.invoice.issue"],
            await PermissionsOfAsync(connectionString, AlreadyGrantedRoleId));
        // Cada permiso se concede por separado: quien sólo ve las fallas de Siigo sólo recibe ver las fallas.
        Assert.Equal(
            ["siigo.calls.read", "invoicing.calls.read"],
            await PermissionsOfAsync(connectionString, OnlyCallsRoleId));
    }

    [Fact]
    public async Task RevertingGrantInvoicingPermissionsRemovesOnlyTheInvoicingCodes()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeInvoicing, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, InvoicingRolesSql);
        await migrator.MigrateAsync(
            MigrationId(context, "_GrantInvoicingPermissions"), TestContext.Current.CancellationToken);

        await migrator.MigrateAsync(BeforeInvoicing, TestContext.Current.CancellationToken);

        Assert.Equal(
            ["catalog.product.read", "siigo.invoice.issue", "siigo.settings.manage"],
            await PermissionsOfAsync(connectionString, SiigoRoleId));
        Assert.Equal(
            ["catalog.product.read", "quotations.order.read"],
            await PermissionsOfAsync(connectionString, PlainRoleId));
        Assert.Equal(["siigo.calls.read"], await PermissionsOfAsync(connectionString, OnlyCallsRoleId));
    }

    // Tarjeta 511, CA-2: entre `GrantInvoicingPermissions` y el retiro de `siigo.*` un rol pudo guardarse sólo con el permiso
    // viejo. Antes de quitarlos, cada uno recibe el equivalente que le falte; los viejos no se tocan.
    private const string SettingsOnlyRoleId = "01900000-0000-7000-8000-00000000d105";

    [Fact]
    public async Task ARoleSavedAfterTheFirstGrantGetsTheMissingEquivalentAndKeepsTheOldOnes()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(
            MigrationId(context, "_GrantInvoicingPermissions"), TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, $"""
            INSERT INTO "authorization".roles (
                id, tenant_id, key, display_name, description, version, created_at, updated_at, permissions)
            VALUES
                ('{SiigoRoleId}', '01900000-0000-7000-8000-00000000d002', 'facturacion', 'Facturación', '', 1, now(), now(),
                 ARRAY['siigo.invoice.issue', 'siigo.calls.read', 'invoicing.calls.read']),
                ('{PlainRoleId}', '01900000-0000-7000-8000-00000000d002', 'ventas', 'Ventas', '', 1, now(), now(),
                 ARRAY['catalog.product.read', 'quotations.order.read']),
                ('{AlreadyGrantedRoleId}', '01900000-0000-7000-8000-00000000d002', 'mixto', 'Mixto', '', 1, now(), now(),
                 ARRAY['siigo.invoice.issue', 'invoicing.invoice.issue']),
                ('{SettingsOnlyRoleId}', '01900000-0000-7000-8000-00000000d002', 'config', 'Configuración', '', 1, now(), now(),
                 ARRAY['siigo.settings.manage']);
            """);

        await migrator.MigrateAsync(
            MigrationId(context, "_CompleteInvoicingPermissionsForSiigoRoles"), TestContext.Current.CancellationToken);

        Assert.Equal(
            ["siigo.invoice.issue", "siigo.calls.read", "invoicing.calls.read", "invoicing.invoice.issue"],
            await PermissionsOfAsync(connectionString, SiigoRoleId));
        Assert.Equal(
            ["catalog.product.read", "quotations.order.read"],
            await PermissionsOfAsync(connectionString, PlainRoleId));
        Assert.Equal(
            ["siigo.invoice.issue", "invoicing.invoice.issue"],
            await PermissionsOfAsync(connectionString, AlreadyGrantedRoleId));
        Assert.Equal(
            ["siigo.settings.manage", "invoicing.settings.manage"],
            await PermissionsOfAsync(connectionString, SettingsOnlyRoleId));
    }

    private static async Task<string[]> PermissionsOfAsync(string connectionString, string roleId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"""SELECT permissions FROM "authorization".roles WHERE id = '{roleId}'""", connection);
        return (string[])(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static AuthorizationDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AuthorizationDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "authorization"))
            .Options);

    private static string MigrationId(AuthorizationDbContext context, string suffix) =>
        context.Database.GetMigrations().Single(id => id.EndsWith(suffix, StringComparison.Ordinal));

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string[]> PermissionsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $"""SELECT permissions FROM "authorization".roles WHERE id = '{RoleId}'""", connection);
        return (string[])(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
