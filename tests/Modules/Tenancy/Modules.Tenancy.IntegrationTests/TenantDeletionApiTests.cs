using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Hr.Application;
using Modules.Payroll.Application;
using Modules.Quotations.Application;
using Modules.Storage.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure;
using Modules.Tenancy.Infrastructure.Persistence;
using Modules.Wms.Application;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using static Modules.Tenancy.IntegrationTests.TenantModulesApiTests;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>Spec 2026-12-08: las rutas de eliminación de una empresa, con el stub de desarrollo y el operador simulado.</summary>
public sealed class TenantDeletionApiTests
{
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    private static readonly string[] DeletePermissions =
        ["operator.tenants.read", "operator.tenants.manage", "operator.tenants.delete"];

    [Fact]
    public async Task ThePreviewReturnsEveryCountAndTellsApartTheAccounts()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, ownerId) = await RegisterAsync(factory);
        var (otherTenantId, _) = await RegisterAsync(factory);
        var removedElsewhereToo = Guid.CreateVersion7();
        await AddMembershipsAsync(
            factory,
            (ownerId, otherTenantId, Removed: false),                // viva aquí y allá: pierde acceso
            (Guid.CreateVersion7(), tenantId, Removed: false),       // sólo aquí: se borra
            (Guid.CreateVersion7(), tenantId, Removed: true),        // quitada aquí y en ningún otro lado: se borra
            (removedElsewhereToo, tenantId, Removed: true),          // quitada aquí, viva allá: ni una cosa ni la otra
            (removedElsewhereToo, otherTenantId, Removed: false));
        using var client = Client(factory);

        var preview = await client.GetFromJsonAsync<JsonElement>(
            Url($"tenants/{tenantId}/deletion-preview"), TestContext.Current.CancellationToken);

        var counts = preview.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetInt32());
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["invoices"] = 0, ["orders"] = 0, ["payments"] = 0, ["payrollPeriods"] = 0, ["customers"] = 0, ["products"] = 0,
                ["quotations"] = 0, ["conversations"] = 0, ["files"] = 0, ["accountsDeleted"] = 2, ["accountsLosingAccess"] = 1,
            },
            counts);
    }

    [Fact]
    public async Task RequestingTheDeletionLeavesItRunningAndRefusesASecondOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        var slug = await SuspendAsync(client, tenantId);

        await AssertProblemAsync(await DeleteAsync(client, tenantId, null, slug),
            (HttpStatusCode)428, "precondition.if_match_required");
        await AssertProblemAsync(await DeleteAsync(client, tenantId, "\"1\"", slug),
            HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        var wrongSlug = await DeleteAsync(client, tenantId, "\"2\"", "otra");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongSlug.StatusCode);
        var problem = await wrongSlug.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("confirmationSlug", out _));

        var accepted = await DeleteAsync(client, tenantId, "\"2\"", slug);

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var detail = await accepted.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(3, detail.GetProperty("version").GetInt64());
        Assert.Equal("Running", detail.GetProperty("deletion").GetProperty("state").GetString());
        var read = await client.GetFromJsonAsync<JsonElement>(Url($"tenants/{tenantId}"), TestContext.Current.CancellationToken);
        Assert.Equal("Running", read.GetProperty("deletion").GetProperty("state").GetString());
        Assert.Equal(1, await AuditCountAsync(factory, tenantId, "tenancy.tenant.deletion_requested"));
        await AssertProblemAsync(await DeleteAsync(client, tenantId, "\"3\"", slug),
            HttpStatusCode.UnprocessableEntity, "tenancy.tenant.deletion_in_progress");
    }

    [Fact]
    public async Task WhileDeletingTheTenantIsLockedAndAFailedDeletionCanBeRetried()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        var slug = await SuspendAsync(client, tenantId);
        Assert.Equal(HttpStatusCode.Accepted, (await DeleteAsync(client, tenantId, "\"2\"", slug)).StatusCode);

        await AssertProblemAsync(await StatusAsync(client, tenantId, "\"3\"", "active", "correction"),
            HttpStatusCode.UnprocessableEntity, "tenancy.tenant.deletion_in_progress");
        await FailAsync(factory, tenantId);
        var list = await client.GetFromJsonAsync<JsonElement>(Url($"tenants?search={slug}"), TestContext.Current.CancellationToken);
        Assert.Equal("Failed", list.GetProperty("items")[0].GetProperty("deletion").GetProperty("state").GetString());

        var retried = await client.PostAsync(Url($"tenants/{tenantId}/deletion/retry"), null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        var detail = await retried.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("Running", detail.GetProperty("deletion").GetProperty("state").GetString());
        Assert.Equal(1, await AuditCountAsync(factory, tenantId, "tenancy.tenant.deletion_retried"));
    }

    [Fact]
    public async Task ManagingTenantsIsNotEnoughToDeleteOne()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = StubClient(
            factory, Guid.CreateVersion7(), OperatorTenantId, "operator.tenants.read", "operator.tenants.manage");
        var slug = await SuspendAsync(client, tenantId);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.GetAsync(Url($"tenants/{tenantId}/deletion-preview"), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(client, tenantId, "\"2\"", slug)).StatusCode);
    }

    /// <summary>Las columnas con <c>tenant_id</c> que esta rebanada deja sin filas (spec 2026-12-08 §2.6), escritas a mano: la
    /// lista no sale de lo que el código declara.</summary>
    private static readonly string[] CoveredTables =
    [
        "api_access.api_key_requests", "api_access.api_keys", "authorization.role_seeds", "authorization.role_template_seeds",
        "authorization.roles", "identity.user_preferences", "identity.user_table_preferences", "notifications.hr_birthday_deliveries",
        "notifications.in_app_notifications", "notifications.notifications", "notifications.push_deliveries",
        "notifications.push_devices", "notifications.task_notice_escalations", "platform.request_failures",
        "quotations.tenant_minimum_totals", "quotations.tenant_quotation_settings", "tenancy.memberships", "tenancy.tenant_changes",
        "tenancy.tenant_modules", "tenancy.tenant_price_roundings", "tenancy.tenant_providers",
        "tenancy.tenant_settings_change_log",
    ];

    private static readonly string[] InvitedRoles = ["advisor"];
    private static readonly string[] RolePermissions = ["advisorship.read"];
    private static readonly string[] KeyScopes = ["whatsapp.templates.send"];

    [Fact]
    public async Task TheDeletedTenantLeavesNoRowInTheCoveredTables()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, ownerId) = await RegisterAsync(factory);
        var (bystanderId, bystanderOwnerId) = await RegisterAsync(factory);
        await UseTheTenantAsync(factory, tenantId, ownerId);
        await UseTheTenantAsync(factory, bystanderId, bystanderOwnerId);
        using var client = Client(factory);
        var slug = await SuspendAsync(client, tenantId);
        var seeded = await RowsAsync(factory, tenantId);
        Assert.All(seeded, table => Assert.True(table.Value > 0, $"{table.Key} has no row to delete"));
        var bystanderRows = await RowsAsync(factory, bystanderId);
        Assert.Equal(HttpStatusCode.Accepted, (await DeleteAsync(client, tenantId, "\"2\"", slug)).StatusCode);

        await DrainAsync(factory);

        Assert.Equal("Completed", await DeletionStatusAsync(factory, tenantId));
        Assert.All(await RowsAsync(factory, tenantId), table => Assert.True(table.Value == 0, $"{table.Key} kept {table.Value}"));
        Assert.Equal(0, await ScalarAsync(factory, "SELECT count(*) AS \"Value\" FROM tenancy.tenants WHERE id = {0}", tenantId));
        Assert.Equal(bystanderRows, await RowsAsync(factory, bystanderId));
        Assert.Equal(1, await AuditCountAsync(factory, tenantId, "tenancy.tenant.deleted"));
        // El dueño y el invitado: por este evento OrphanUserCleanupWorker decide sobre sus cuentas.
        Assert.Equal(2, await ScalarAsync(
            factory,
            "SELECT count(*) AS \"Value\" FROM platform.outbox_messages WHERE event_name = 'tenancy.membership-removed.v1' AND payload::text LIKE '%' || {0}::text || '%'",
            tenantId));
        var missing = await client.GetAsync(Url($"tenants/{tenantId}"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task TheDeletedTenantFilesLeaveBothBuckets()
    {
        await using var database = await StartDatabaseAsync();
        var buckets = new Buckets();
        using var factory = Host(database.GetConnectionString(), buckets.Register);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        var (bystanderId, bystanderOwnerId) = await RegisterAsync(factory);
        await UploadLogoAndAbandonedUploadAsync(factory, buckets, tenantId, ownerId);
        await UploadLogoAndAbandonedUploadAsync(factory, buckets, bystanderId, bystanderOwnerId);
        var bystanderPrivate = KeysOf(buckets.Private.Keys, bystanderId);
        var bystanderPublic = KeysOf(buckets.Public.Keys, bystanderId);
        Assert.NotEmpty(KeysOf(buckets.Private.Keys, tenantId));
        Assert.NotEmpty(KeysOf(buckets.Public.Keys, tenantId));
        using var client = Client(factory);
        var preview = await client.GetFromJsonAsync<JsonElement>(
            Url($"tenants/{tenantId}/deletion-preview"), TestContext.Current.CancellationToken);
        Assert.Equal(2, preview.GetProperty("files").GetInt32());
        await RequestDeletionAsync(client, tenantId);

        await DrainAsync(factory);

        Assert.Equal("Completed", await DeletionStatusAsync(factory, tenantId));
        Assert.Empty(KeysOf(buckets.Private.Keys, tenantId));
        Assert.Empty(KeysOf(buckets.Public.Keys, tenantId));
        Assert.Equal(0, await FileRowsAsync(factory, tenantId));
        Assert.Equal(bystanderPrivate, KeysOf(buckets.Private.Keys, bystanderId));
        Assert.Equal(bystanderPublic, KeysOf(buckets.Public.Keys, bystanderId));
        Assert.Equal(2, await FileRowsAsync(factory, bystanderId));
    }

    [Fact]
    public async Task AnR2FailureKeepsTheRowsForTheRetry()
    {
        await using var database = await StartDatabaseAsync();
        var buckets = new Buckets();
        using var factory = Host(database.GetConnectionString(), buckets.Register);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        await UploadLogoAndAbandonedUploadAsync(factory, buckets, tenantId, ownerId);
        using var client = Client(factory);
        await RequestDeletionAsync(client, tenantId);
        buckets.Private.FailDeletes = true;

        await DrainAsync(factory);

        Assert.Equal("Running", await DeletionStatusAsync(factory, tenantId));
        Assert.Equal(2, await FileRowsAsync(factory, tenantId));
        Assert.NotEmpty(KeysOf(buckets.Private.Keys, tenantId));
        Assert.Equal(1, await ScalarAsync(factory, "SELECT count(*) AS \"Value\" FROM tenancy.tenants WHERE id = {0}", tenantId));
    }

    // Spec 2026-12-09, criterios 1 y 4: una empresa con cotización, pedido (con la copia pública de su comprobante de pago), venta de
    // caja, cliente y producto se elimina sin responder deletion_unsupported_data, con todos sus archivos.
    [Fact]
    public async Task ATenantWithSalesIsDeletedWithItsFiles()
    {
        await using var database = await StartDatabaseAsync();
        var buckets = new Buckets();
        using var factory = Host(database.GetConnectionString(), buckets.Register, publicPaymentProofLinks: true);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        var (bystanderId, bystanderOwnerId) = await RegisterAsync(factory);
        await SeedSalesAsync(factory, buckets, tenantId, ownerId);
        await SeedSalesAsync(factory, buckets, bystanderId, bystanderOwnerId);
        var proofKey = await ScalarTextAsync(factory, tenantId);
        var bystanderProofKey = await ScalarTextAsync(factory, bystanderId);
        Assert.Contains(proofKey, buckets.Public.Keys);
        var privateBefore = KeysOf(buckets.Private.Keys, tenantId);
        Assert.NotEmpty(privateBefore);
        var bystanderPrivate = KeysOf(buckets.Private.Keys, bystanderId);
        var bystanderRows = await PurgerRowsAsync(factory, bystanderId);
        var seeded = await PurgerRowsAsync(factory, tenantId);
        foreach (var table in SeededSalesTables)
        {
            Assert.True(seeded[table] > 0, $"{table} was not seeded");
        }

        using var client = Client(factory);
        var slug = await SuspendAsync(client, tenantId);
        var accepted = await DeleteAsync(client, tenantId, await IfMatchAsync(client, tenantId), slug);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);

        await DrainAsync(factory);

        Assert.Equal("Completed", await DeletionStatusAsync(factory, tenantId));
        Assert.Equal(0, await ScalarAsync(factory, "SELECT count(*) AS \"Value\" FROM tenancy.tenants WHERE id = {0}", tenantId));
        Assert.All(await PurgerRowsAsync(factory, tenantId), table => Assert.True(table.Value == 0, $"{table.Key} kept {table.Value}"));
        // La copia pública del comprobante (clave sin empresa) y todos los archivos de los dos buckets se fueron; la testigo sigue.
        Assert.DoesNotContain(proofKey, buckets.Public.Keys);
        Assert.Empty(KeysOf(buckets.Private.Keys, tenantId));
        Assert.Empty(KeysOf(buckets.Public.Keys, tenantId));
        Assert.Equal(0, await FileRowsAsync(factory, tenantId));
        Assert.Contains(bystanderProofKey, buckets.Public.Keys);
        Assert.Equal(bystanderPrivate, KeysOf(buckets.Private.Keys, bystanderId));
        Assert.Equal(bystanderRows, await PurgerRowsAsync(factory, bystanderId));
    }

    // Spec 2026-12-10, criterios 1, 2 y 4: una empresa con un empleado con contrato y su PDF, un periodo de nómina y una bodega con un
    // ajuste contabilizado (movimientos del ledger y saldos) se elimina sin responder deletion_unsupported_data, con su PDF. La testigo
    // queda igual: sus filas, su PDF y sus movimientos del ledger con los mismos ids.
    [Fact]
    public async Task ATenantWithPayrollContractsAndInventoryIsDeletedWithItsFiles()
    {
        await using var database = await StartDatabaseAsync();
        var buckets = new Buckets();
        using var factory = Host(database.GetConnectionString(), buckets.Register);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        var (bystanderId, bystanderOwnerId) = await RegisterAsync(factory);
        await SeedPayrollContractsAndInventoryAsync(factory, buckets, tenantId, ownerId);
        await SeedPayrollContractsAndInventoryAsync(factory, buckets, bystanderId, bystanderOwnerId);
        Assert.NotEmpty(KeysOf(buckets.Private.Keys, tenantId));
        var bystanderPrivate = KeysOf(buckets.Private.Keys, bystanderId);
        Assert.NotEmpty(bystanderPrivate);
        var bystanderRows = await PurgerRowsAsync(factory, bystanderId, PayrollAndInventorySources);
        var bystanderMovements = await MovementIdsAsync(factory, bystanderId);
        Assert.NotEmpty(bystanderMovements);
        var seeded = await PurgerRowsAsync(factory, tenantId, PayrollAndInventorySources);
        foreach (var table in SeededPayrollAndInventoryTables)
        {
            Assert.True(seeded[table] > 0, $"{table} was not seeded");
        }

        using var client = Client(factory);
        var slug = await SuspendAsync(client, tenantId);
        var preview = await client.GetFromJsonAsync<JsonElement>(
            Url($"tenants/{tenantId}/deletion-preview"), TestContext.Current.CancellationToken);
        Assert.Equal(1, preview.GetProperty("payrollPeriods").GetInt32());
        var accepted = await DeleteAsync(client, tenantId, await IfMatchAsync(client, tenantId), slug);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);

        await DrainAsync(factory);

        Assert.Equal("Completed", await DeletionStatusAsync(factory, tenantId));
        Assert.All(
            await PurgerRowsAsync(factory, tenantId, PayrollAndInventorySources),
            table => Assert.True(table.Value == 0, $"{table.Key} kept {table.Value}"));
        Assert.Empty(KeysOf(buckets.Private.Keys, tenantId));
        Assert.Equal(0, await FileRowsAsync(factory, tenantId));
        Assert.Equal(1, await AuditCountAsync(factory, tenantId, "tenancy.tenant.deleted"));
        Assert.Equal(bystanderPrivate, KeysOf(buckets.Private.Keys, bystanderId));
        Assert.Equal(bystanderRows, await PurgerRowsAsync(factory, bystanderId, PayrollAndInventorySources));
        Assert.Equal(bystanderMovements, await MovementIdsAsync(factory, bystanderId));
    }

    // Criterio 3: después de eliminar una empresa con bodega, el ledger de la que queda sigue sin admitir un DELETE fuera de una
    // eliminación, por la misma conexión de la API.
    [Fact]
    public async Task ALedgerDeleteOutsideADeletionStillFails()
    {
        await using var database = await StartDatabaseAsync();
        var buckets = new Buckets();
        using var factory = Host(database.GetConnectionString(), buckets.Register);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        var (bystanderId, bystanderOwnerId) = await RegisterAsync(factory);
        await SeedPayrollContractsAndInventoryAsync(factory, buckets, tenantId, ownerId);
        await SeedPayrollContractsAndInventoryAsync(factory, buckets, bystanderId, bystanderOwnerId);
        using var client = Client(factory);
        await RequestDeletionAsync(client, tenantId);
        await DrainAsync(factory);
        Assert.Equal("Completed", await DeletionStatusAsync(factory, tenantId));
        var movements = await MovementIdsAsync(factory, bystanderId);

        await using var scope = factory.Services.CreateAsyncScope();
        var exception = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
                $"DELETE FROM wms.stock_movements WHERE tenant_id = {bystanderId}", TestContext.Current.CancellationToken));

        Assert.Equal("wms.ledger.immutable", exception.MessageText);
        Assert.Equal(movements, await MovementIdsAsync(factory, bystanderId));
    }

    [Fact]
    public async Task ThePreviewCountsTheSalesModules()
    {
        await using var database = await StartDatabaseAsync();
        var buckets = new Buckets();
        using var factory = Host(database.GetConnectionString(), buckets.Register, publicPaymentProofLinks: true);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        var (bystanderId, bystanderOwnerId) = await RegisterAsync(factory);
        await SeedSalesAsync(factory, buckets, tenantId, ownerId);
        await SeedSalesAsync(factory, buckets, bystanderId, bystanderOwnerId);
        using var client = Client(factory);
        await SuspendAsync(client, tenantId);

        var preview = await client.GetFromJsonAsync<JsonElement>(
            Url($"tenants/{tenantId}/deletion-preview"), TestContext.Current.CancellationToken);

        var counts = preview.EnumerateObject()
            .Where(property => property.Name is "orders" or "quotations" or "payments" or "customers" or "products" or "invoices")
            .ToDictionary(property => property.Name, property => property.Value.GetInt32());
        // Un pago es el comprobante del pedido y el otro el de la venta de caja; las facturas las cubre SiigoTenantDataPurgerTests
        // (Siigo necesita su doble de la API de Siigo, que vive en su proyecto).
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["orders"] = 1, ["quotations"] = 1, ["payments"] = 2, ["customers"] = 1, ["products"] = 1, ["invoices"] = 0,
            },
            counts);
        Assert.True(preview.GetProperty("files").GetInt32() > 0);
    }

    [Fact]
    public async Task AnInactiveTenantDisappearsAndItsSlugCanBeRegisteredAgain()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        var slug = (await DetailAsync(client, tenantId)).GetProperty("slug").GetString()!;
        await RequestDeletionAsync(client, tenantId);

        await DrainAsync(factory);

        var list = await client.GetFromJsonAsync<JsonElement>(Url($"tenants?search={slug}"), TestContext.Current.CancellationToken);
        Assert.Empty(list.GetProperty("items").EnumerateArray());
        await AssertProblemAsync(
            await client.GetAsync(Url($"tenants/{tenantId}"), TestContext.Current.CancellationToken),
            HttpStatusCode.NotFound, "tenancy.tenant.not_found");
        using var visitor = StubClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        visitor.DefaultRequestHeaders.Add("X-Email", $"owner-{Guid.CreateVersion7():N}@example.com");
        visitor.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        await AssertCreatedAsync(await visitor.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Otra vez",
                slug,
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AccountsOnlyInTheTenantAreDeletedAndOthersKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, onlyHereId) = await RegisterAsync(factory);
        var (otherTenantId, alsoElsewhereId) = await RegisterAsync(factory);
        await AddMembershipsAsync(factory, (alsoElsewhereId, tenantId, Removed: false));
        using var client = Client(factory);
        await RequestDeletionAsync(client, tenantId);

        await DrainAsync(factory);

        // Las cuentas las decide OrphanUserCleanupWorker, que corre en el host: hay que esperar sus dos avisos.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        while (await ScalarAsync(
                   factory,
                   """
                   SELECT count(*) AS "Value" FROM identity.inbox_messages inbox
                     JOIN platform.outbox_messages message ON message.id = inbox.message_id
                    WHERE inbox.consumer = 'identity.orphan-user-cleanup' AND inbox.processed_at IS NOT NULL
                      AND message.payload::text LIKE '%' || {0}::text || '%'
                   """,
                   tenantId) < 2)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The orphan cleanup never handled both memberships.");
            await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
        }

        const string Users = "SELECT count(*) AS \"Value\" FROM identity.users WHERE id = {0}";
        Assert.Equal(0, await ScalarAsync(factory, Users, onlyHereId));
        Assert.Equal(1, await ScalarAsync(factory, Users, alsoElsewhereId));
        const string Memberships = "SELECT count(*) AS \"Value\" FROM tenancy.memberships WHERE user_id = {0}";
        Assert.Equal(1, await ScalarAsync(factory, Memberships, alsoElsewhereId));
        Assert.Equal(1, await ScalarAsync(
            factory, "SELECT count(*) AS \"Value\" FROM tenancy.memberships WHERE tenant_id = {0}", otherTenantId));
    }

    // Tarjeta 720: los eventos de la empresa eliminada llevan nombres. Se purgan cuando los consumidores con efecto fuera de ella
    // (auditoría, cuentas) ya los procesaron, así que aquí corren los workers de verdad.
    [Fact]
    public async Task TheDeletedTenantEndsWithNoOutboxRows()
    {
        await using var database = await StartDatabaseAsync();
        var clock = new AdvancingClock();
        using var factory = Host(database.GetConnectionString(), services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(clock);
        });
        var (tenantId, ownerId) = await RegisterAsync(factory);
        await AddMembershipsAsync(factory, (Guid.CreateVersion7(), tenantId, Removed: false));
        await AddProjectsEventAsync(factory, tenantId);
        using var client = Client(factory);
        await RequestDeletionAsync(client, tenantId);

        await DrainAsync(factory);

        Assert.Equal("Completed", await DeletionStatusAsync(factory, tenantId));
        Assert.True(await OutboxRowsAsync(factory, tenantId) > 0, "The tenant has no outbox row to purge.");
        const string AuditEntries = "SELECT count(*) AS \"Value\" FROM audit.entries WHERE tenant_id = {0}";
        var audited = await ScalarAsync(factory, AuditEntries, tenantId);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        do
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The outbox rows of the deleted tenant were never purged.");
            await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
            clock.Offset += TimeSpan.FromMinutes(16);
            await DrainAsync(factory);
        }
        while (await OutboxRowsAsync(factory, tenantId) > 0);

        Assert.Equal(0, await ScalarAsync(factory, "SELECT count(*) AS \"Value\" FROM identity.users WHERE id = {0}", ownerId));
        Assert.True(await ScalarAsync(factory, AuditEntries, tenantId) >= audited, "The purge lost audit entries.");
        Assert.Equal(1, await AuditCountAsync(factory, tenantId, "tenancy.tenant.deleted"));
        clock.Offset += TimeSpan.FromMinutes(16);
        await DrainAsync(factory);
        Assert.Equal(0, await ScalarAsync(
            factory,
            "SELECT count(*) AS \"Value\" FROM tenancy.tenant_deletions WHERE tenant_id = {0} AND outbox_purge_due_at IS NOT NULL",
            tenantId));
    }

    [Fact]
    public async Task AFailingOutboxPurgeKeepsTheDeletionCompleted()
    {
        await using var database = await StartDatabaseAsync();
        var clock = new AdvancingClock();
        using var factory = Host(database.GetConnectionString(), services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(clock);
            services.RemoveAll<ITenantOutboxPurge>();
            services.AddSingleton<ITenantOutboxPurge, FailingOutboxPurge>();
        });
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        await RequestDeletionAsync(client, tenantId);
        await DrainAsync(factory);
        clock.Offset = TimeSpan.FromMinutes(16);
        var before = clock.UtcNow;

        await DrainAsync(factory);

        Assert.Equal("Completed", await DeletionStatusAsync(factory, tenantId));
        await using var scope = factory.Services.CreateAsyncScope();
        var due = await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<DateTimeOffset>(
                $"SELECT outbox_purge_due_at AS \"Value\" FROM tenancy.tenant_deletions WHERE tenant_id = {tenantId}")
            .SingleAsync(TestContext.Current.CancellationToken);
        Assert.InRange(due, before.AddMinutes(14), clock.UtcNow.AddMinutes(15));
    }

    [Fact]
    public async Task AFailingOutboxPurgeDoesNotStopTheOthers()
    {
        await using var database = await StartDatabaseAsync();
        var clock = new AdvancingClock();
        var purge = new FirstFailingOutboxPurge();
        using var factory = Host(database.GetConnectionString(), services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(clock);
            services.RemoveAll<ITenantOutboxPurge>();
            services.AddSingleton<ITenantOutboxPurge>(purge);
        });
        var (first, _) = await RegisterAsync(factory);
        var (second, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        await RequestDeletionAsync(client, first);
        await RequestDeletionAsync(client, second);
        await DrainAsync(factory);
        clock.Offset = TimeSpan.FromMinutes(16);
        var logger = new CapturingWorkerLogger();

        await ActivatorUtilities.CreateInstance<TenantDeletionWorker>(factory.Services, logger)
            .DrainAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, purge.Tenants.Count);
        const string Pending =
            "SELECT count(*) AS \"Value\" FROM tenancy.tenant_deletions WHERE tenant_id = {0} AND outbox_purge_due_at IS NOT NULL";
        Assert.Equal(1, await ScalarAsync(factory, Pending, purge.Tenants[0]));
        Assert.Equal(0, await ScalarAsync(factory, Pending, purge.Tenants[1]));
        await using var scope = factory.Services.CreateAsyncScope();
        var failed = purge.Tenants[0];
        var deletionId = await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM tenancy.tenant_deletions WHERE tenant_id = {failed}")
            .SingleAsync(TestContext.Current.CancellationToken);
        Assert.Contains(deletionId.ToString(), Assert.Single(logger.Errors), StringComparison.Ordinal);
    }

    private sealed class FirstFailingOutboxPurge : ITenantOutboxPurge
    {
        public List<Guid> Tenants { get; } = [];

        public Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Tenants.Add(tenantId);
            return Tenants.Count == 1 ? throw new TimeoutException("The database did not answer.") : Task.FromResult(0);
        }
    }

    private sealed class CapturingWorkerLogger : ILogger<TenantDeletionWorker>
    {
        public List<string> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                Errors.Add(formatter(state, exception));
            }
        }
    }

    private sealed class FailingOutboxPurge : ITenantOutboxPurge
    {
        public Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new TimeoutException("The database did not answer.");
    }

    /// <summary>Las filas del outbox cuyo payload nombra a la empresa en cualquier parte: a propósito no repite el filtro de la purga.</summary>
    private static Task<long> OutboxRowsAsync(QepApiFactory factory, Guid tenantId) =>
        ScalarAsync(
            factory,
            "SELECT count(*) AS \"Value\" FROM platform.outbox_messages WHERE strpos(payload::text, {0}::text) > 0",
            tenantId);

    /// <summary>Un evento de Proyectos, que lleva el nombre del proyecto.</summary>
    private static async Task AddProjectsEventAsync(QepApiFactory factory, Guid tenantId)
    {
        var payload = JsonSerializer.Serialize(new
        {
            tenantId,
            projectId = Guid.CreateVersion7(),
            projectName = "Portal de pacientes",
            chargeId = Guid.CreateVersion7(),
            cutOn = "2026-11-30",
            occurredAt = DateTimeOffset.UtcNow,
        });
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES (gen_random_uuid(), 'projects.billing-cut.ready.v1', {payload}::jsonb, 'test', now(), 0)
            """,
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnActiveTenantIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        var slug = (await DetailAsync(client, tenantId)).GetProperty("slug").GetString()!;

        await AssertRejectedAsync(
            factory, client, tenantId, slug, HttpStatusCode.UnprocessableEntity, "tenancy.tenant.not_inactive");
    }

    [Fact]
    public async Task TheOperatorTenantIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            dbContext.Tenants.Add(Tenant.Create(
                new TenantId(OperatorTenantId), "operadora", "Operadora", "es-CO", "America/Bogota", "yyyy-MM-dd",
                MembershipId.New(), DateTimeOffset.UtcNow));
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using var client = Client(factory);

        await AssertRejectedAsync(
            factory, client, OperatorTenantId, "operadora",
            HttpStatusCode.UnprocessableEntity, "tenancy.tenant.operator_cannot_be_deleted");
    }

    [Fact]
    public async Task AWrongSlugIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        await SuspendAsync(client, tenantId);
        var ifMatch = await IfMatchAsync(client, tenantId);

        var response = await DeleteAsync(client, tenantId, ifMatch, "otra");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("confirmationSlug", out _));
        await AssertNothingChangedAsync(factory, client, tenantId, ifMatch);
    }

    [Fact]
    public async Task AMissingIfMatchIs428()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        var slug = await SuspendAsync(client, tenantId);
        var ifMatch = await IfMatchAsync(client, tenantId);

        await AssertProblemAsync(
            await DeleteAsync(client, tenantId, null, slug), (HttpStatusCode)428, "precondition.if_match_required");

        await AssertNothingChangedAsync(factory, client, tenantId, ifMatch);
    }

    [Fact]
    public async Task AStaleIfMatchIs412()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = Host(database.GetConnectionString());
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        var stale = await IfMatchAsync(client, tenantId);
        var slug = await SuspendAsync(client, tenantId);
        var ifMatch = await IfMatchAsync(client, tenantId);

        await AssertProblemAsync(
            await DeleteAsync(client, tenantId, stale, slug), HttpStatusCode.PreconditionFailed, "concurrency.conflict");

        await AssertNothingChangedAsync(factory, client, tenantId, ifMatch);
    }

    [Fact]
    public async Task AFailureLeavesFailedAndTheRetryFinishes()
    {
        await using var database = await StartDatabaseAsync();
        var clock = new AdvancingClock();
        var fault = new PurgeFault { Broken = true };
        using var factory = Host(database.GetConnectionString(), services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(clock);
            services.AddSingleton<ITenantDataPurger>(new FaultyPurger(fault));
        });
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = Client(factory);
        await RequestDeletionAsync(client, tenantId);

        await DrainAsync(factory);
        clock.Offset = TimeSpan.FromMinutes(11);
        await DrainAsync(factory);
        Assert.Equal("Running", (await DetailAsync(client, tenantId)).GetProperty("deletion").GetProperty("state").GetString());
        clock.Offset = TimeSpan.FromMinutes(27);
        await DrainAsync(factory);

        Assert.Equal("Failed", (await DetailAsync(client, tenantId)).GetProperty("deletion").GetProperty("state").GetString());
        fault.Broken = false;
        var retried = await client.PostAsync(Url($"tenants/{tenantId}/deletion/retry"), null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        var detail = await retried.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("Running", detail.GetProperty("deletion").GetProperty("state").GetString());

        await DrainAsync(factory);

        Assert.Equal("Completed", await DeletionStatusAsync(factory, tenantId));
        var missing = await client.GetAsync(Url($"tenants/{tenantId}"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    /// <summary>El reloj de verdad, corrido hacia adelante para vencer los leases sin esperarlos.</summary>
    private sealed class AdvancingClock : IClock
    {
        public TimeSpan Offset { get; set; }

        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Offset;
    }

    private sealed class PurgeFault
    {
        public bool Broken { get; set; }
    }

    /// <summary>Un módulo cuya purga falla: se registra después de los reales, así que cae a mitad de la eliminación.</summary>
    private sealed class FaultyPurger(PurgeFault fault) : ITenantDataPurger
    {
        public string Source => "faulty";

        public int Stage => TenantDataPurgeStage.Default;

        public IReadOnlyCollection<TenantDataTable> Tables => [];

        public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(TenantDataCounts.Zero);

        public Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
            fault.Broken ? throw new TimeoutException("The module did not answer.") : Task.FromResult(0);
    }

    /// <summary>El rechazo del contrato y nada cambiado: la misma versión, sin eliminación y sin auditoría de la solicitud.</summary>
    private static async Task AssertRejectedAsync(
        QepApiFactory factory, HttpClient client, Guid tenantId, string slug, HttpStatusCode status, string code)
    {
        var ifMatch = await IfMatchAsync(client, tenantId);

        await AssertProblemAsync(await DeleteAsync(client, tenantId, ifMatch, slug), status, code);

        await AssertNothingChangedAsync(factory, client, tenantId, ifMatch);
    }

    private static async Task AssertNothingChangedAsync(QepApiFactory factory, HttpClient client, Guid tenantId, string ifMatch)
    {
        Assert.Equal(ifMatch, await IfMatchAsync(client, tenantId));
        Assert.Equal(0, await ScalarAsync(
            factory, "SELECT count(*) AS \"Value\" FROM tenancy.tenant_deletions WHERE tenant_id = {0}", tenantId));
        Assert.Equal(0, await AuditCountAsync(factory, tenantId, "tenancy.tenant.deletion_requested"));
    }

    /// <summary>Los dos buckets en memoria: R2 es el borde, lo demás es el producto real.</summary>
    private sealed class Buckets
    {
        public TenantLogoApiTests.InMemoryObjectStorage Private { get; } = new();

        public TenantLogoApiTests.InMemoryPublicObjectStorage Public { get; } = new();

        public void Register(IServiceCollection services)
        {
            services.RemoveAll<IObjectStorage>();
            services.AddSingleton<IObjectStorage>(Private);
            services.RemoveAll<IPublicObjectStorage>();
            services.AddSingleton<IPublicObjectStorage>(Public);
            // Marcar una cotización como enviada genera su PDF: el renderer real sale a qcode-pdf por la red, y ninguna prueba lo hace.
            services.RemoveAll<IQuotationPdfRenderer>();
            services.AddSingleton<IQuotationPdfRenderer, StubPdfRenderer>();
        }
    }

    /// <summary>Devuelve una cabecera de PDF válida y nada más: lo que esta prueba mira son las filas y los archivos, no el documento.</summary>
    private sealed class StubPdfRenderer : IQuotationPdfRenderer
    {
        public Task<byte[]> RenderAsync(QuotationPdfDocument document, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]>([0x25, 0x50, 0x44, 0x46]);
    }

    /// <summary>Deja dos archivos: un logo publicado (original, miniatura y copias públicas) y una subida que nunca se completó,
    /// con su objeto de staging y el marcador de procesado.</summary>
    private static async Task UploadLogoAndAbandonedUploadAsync(
        QepApiFactory factory, Buckets buckets, Guid tenantId, Guid ownerId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var owner = StubClient(
            factory, ownerId, tenantId, "storage.file.upload", "tenancy.settings.read", "tenancy.settings.update");
        var logoId = await TenantLogoApiTests.UploadFileAsync(owner, buckets.Private, "image/png", 2048, tenantId.ToString());
        var settings = await owner.GetAsync($"/api/v1/tenants/{tenantId}/settings", cancellationToken);
        using var put = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{tenantId}/settings/logo")
        {
            Content = JsonContent.Create(new { fileId = logoId }),
        };
        put.Headers.TryAddWithoutValidation("If-Match", settings.Headers.ETag!.Tag);
        var published = await owner.SendAsync(put, cancellationToken);
        Assert.True(published.IsSuccessStatusCode, await published.Content.ReadAsStringAsync(cancellationToken));

        var session = await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/files",
            new { ownerId = tenantId, ownerType = "Tenant", name = "otro.png", mimeType = "image/png", sizeBytes = 8 },
            cancellationToken);
        await AssertCreatedAsync(session);
        var stagingKey = (await session.Content.ReadFromJsonAsync<JsonElement>(cancellationToken))
            .GetProperty("storageKey").GetString()!;
        buckets.Private.Upload(stagingKey, [1, 2, 3, 4, 5, 6, 7, 8]);
        buckets.Private.Upload($"{stagingKey}.processed", [1]);
    }

    private static List<string> KeysOf(IEnumerable<string> keys, Guid tenantId) =>
        [.. keys.Where(key => key.Contains(tenantId.ToString("N"), StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

    private static Task<long> FileRowsAsync(QepApiFactory factory, Guid tenantId) =>
        ScalarAsync(factory, "SELECT count(*) AS \"Value\" FROM storage.file_resources WHERE tenant_id = {0}", tenantId);

    /// <summary>Deja al menos una fila en cada tabla cubierta: por la API lo que un operador ve a diario (invitar, un rol, una
    /// clave, una preferencia de tabla) y por SQL lo que sólo escriben otros procesos.</summary>
    private static async Task UseTheTenantAsync(QepApiFactory factory, Guid tenantId, Guid ownerId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await EnableAsync(factory, tenantId, TenantModuleKey.Parse("developer"));
        await EnableAsync(factory, tenantId, TenantModuleKey.Parse("messaging"));
        // Invita y crea un rol: declara los permisos de admin (techo de privilegios).
        using var owner = StubClient(factory, ownerId, tenantId, [.. StubPermissions.Admin(factory.Services)]);
        await AssertCreatedAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/memberships",
            new { email = $"invitado-{Guid.CreateVersion7():N}@example.com", displayName = "Invitado", roles = InvitedRoles },
            cancellationToken));
        await AssertCreatedAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/authorization/roles",
            new { key = "bodega", displayName = "Bodega", description = "", permissions = RolePermissions },
            cancellationToken));
        await AssertCreatedAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/api-keys",
            new { name = "Integración", scopes = KeyScopes },
            cancellationToken));
        var preference = await owner.PutAsJsonAsync(
            "/api/v1/auth/preferences/tables/orders",
            new { columns = new[] { new { id = "client", visible = true } } },
            cancellationToken);
        Assert.True(preference.IsSuccessStatusCode, await preference.Content.ReadAsStringAsync(cancellationToken));
        // El correo de la invitación lo registra el worker de Notifications.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (await ScalarAsync(factory, "SELECT count(*) AS \"Value\" FROM notifications.notifications WHERE tenant_id = {0}", tenantId) == 0)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "The invitation notification never arrived.");
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var sql = scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database;
        await sql.ExecuteSqlAsync(
            $"""
            INSERT INTO identity.user_preferences (user_id, tenant_id, color_scheme, mode, updated_at)
            VALUES ({ownerId}, {tenantId}, 'blue', 'Light', now());
            INSERT INTO "authorization".role_template_seeds (tenant_id, template_key, seeded_at)
            VALUES ({tenantId}, 'prueba', now());
            INSERT INTO api_access.api_key_requests (id, tenant_id, api_key_id, api_key_name, method, path, status_code, trace_id, duration_ms, occurred_at)
            VALUES (gen_random_uuid(), {tenantId}, gen_random_uuid(), 'Integración', 'GET', '/x', 200, 'trace', 1, now());
            INSERT INTO platform.request_failures (id, tenant_id, subject_id, method, path, module, status_code, error_code, message, detail, trace_id, occurred_at)
            VALUES (gen_random_uuid(), {tenantId}, {ownerId}, 'GET', '/x', 'tenancy', 500, 'server.unexpected', 'boom', 'boom', 'trace', now());
            INSERT INTO notifications.in_app_notifications (id, tenant_id, member_id, kind, resource_id, data, dedupe_key, source_message_id, created_at)
            VALUES (gen_random_uuid(), {tenantId}, {ownerId}, 'ExportReady', gen_random_uuid(), jsonb_build_object(), 'prueba', gen_random_uuid(), now());
            INSERT INTO notifications.push_devices (id, tenant_id, member_id, installation_id, platform, token, registered_at, renewed_at)
            VALUES (gen_random_uuid(), {tenantId}, {ownerId}, gen_random_uuid(), 'android', gen_random_uuid()::text, now(), now());
            INSERT INTO notifications.push_deliveries (id, tenant_id, member_id, kind, conversation_id, in_app_notification_id, dedupe_key, status, created_at)
            SELECT gen_random_uuid(), {tenantId}, {ownerId}, 'prueba', gen_random_uuid(), id, 'prueba', 'Sent', now()
              FROM notifications.in_app_notifications WHERE tenant_id = {tenantId} AND dedupe_key = 'prueba';
            INSERT INTO notifications.task_notice_escalations (id, tenant_id, in_app_notification_id, ticket_id, member_id, assigned_by_member_id, due_at, status, created_at)
            SELECT gen_random_uuid(), {tenantId}, id, gen_random_uuid(), {ownerId}, {ownerId}, now(), 'Skipped', now()
              FROM notifications.in_app_notifications WHERE tenant_id = {tenantId} AND dedupe_key = 'prueba';
            INSERT INTO notifications.hr_birthday_deliveries (id, tenant_id, member_id, run_date, channel, connection_id, sent_by_member_id, payload, status, expires_at, created_at)
            VALUES (gen_random_uuid(), {tenantId}, {ownerId}, current_date, 'email', gen_random_uuid(), {ownerId}, jsonb_build_object(), 'Sent', now(), now());
            INSERT INTO quotations.tenant_minimum_totals (tenant_id, currency, amount)
            VALUES ({tenantId}, 'XTS', 1);
            INSERT INTO tenancy.tenant_changes (id, tenant_id, batch_id, kind, from_status, to_status, reason, actor_user_id, occurred_at)
            VALUES (gen_random_uuid(), {tenantId}, gen_random_uuid(), 'tenant_status', 'Suspended', 'Active', 'correction', {ownerId}, now());
            INSERT INTO tenancy.tenant_price_roundings (tenant_id, currency, decimals, mode, updated_at)
            VALUES ({tenantId}, 'COP', 0, 'Nearest', now());
            INSERT INTO tenancy.tenant_providers (tenant_id, provider_key, status, enabled_at, status_changed_at)
            VALUES ({tenantId}, 'zenvia', 'active', now(), now());
            INSERT INTO tenancy.tenant_settings_change_log (id, tenant_id, event_id, version, applied_at)
            VALUES (gen_random_uuid(), {tenantId}, gen_random_uuid(), 1, now())
            """,
            cancellationToken);
    }

    private static async Task AssertCreatedAsync(HttpResponseMessage response) =>
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");

    private static async Task<SortedDictionary<string, long>> RowsAsync(QepApiFactory factory, Guid tenantId)
    {
        var rows = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in CoveredTables)
        {
            var parts = table.Split('.');
            rows[table] = await ScalarAsync(
                factory, $"SELECT count(*) AS \"Value\" FROM \"{parts[0]}\".\"{parts[1]}\" WHERE tenant_id = {{0}}", tenantId);
        }

        return rows;
    }

    private static async Task<long> ScalarAsync(QepApiFactory factory, string sql, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQueryRaw<long>(sql, tenantId)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string> DeletionStatusAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<string>($"SELECT status AS \"Value\" FROM tenancy.tenant_deletions WHERE tenant_id = {tenantId}")
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private static readonly string[] SalesSources =
    [
        "catalog", "customers", "companies", "pos", "pipeline", "quotations", "siigo", "coordinadora", "integrations", "store",
        "purchases", "suppliers", "wholesale",
    ];

    /// <summary>Los purgadores de la rebanada 4 (spec 2026-12-10).</summary>
    private static readonly string[] PayrollAndInventorySources = ["payroll", "hr", "loans", "service_contracts", "wms"];

    /// <summary>Todas las columnas que declaran los purgadores de <paramref name="sources"/> (sin indicar, los de la rebanada de ventas),
    /// con sus filas de la empresa. Salen de lo que el host registra: la lista no se escribe a mano.</summary>
    private static async Task<SortedDictionary<string, long>> PurgerRowsAsync(
        QepApiFactory factory, Guid tenantId, IReadOnlyCollection<string>? sources = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        sources ??= SalesSources;
        var rows = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in scope.ServiceProvider.GetServices<ITenantDataPurger>()
                     .Where(purger => sources.Contains(purger.Source))
                     .SelectMany(purger => purger.Tables))
        {
            rows[$"{table.Schema}.{table.Table}.{table.Column}"] = await ScalarAsync(
                factory, $"SELECT count(*) AS \"Value\" FROM \"{table.Schema}\".\"{table.Table}\" WHERE \"{table.Column}\" = {{0}}", tenantId);
        }

        return rows;
    }

    /// <summary>La clave de la copia pública del comprobante de pago del pedido de la empresa.</summary>
    private static async Task<string> ScalarTextAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<string>($"""
                SELECT p.public_storage_key AS "Value" FROM quotations.order_payment_proofs p
                JOIN quotations.orders o ON o.id = p.order_id WHERE o.tenant_id = {tenantId}
                """)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Lo que <see cref="SeedSalesAsync"/> tiene que dejar: sin esto la prueba afirmaría ceros sobre tablas vacías.</summary>
    private static readonly string[] SeededSalesTables =
    [
        "catalog.products.tenant_id", "customers.customers.tenant_id", "companies.companies.tenant_id", "pos.sales.tenant_id",
        "pos.cash_sessions.tenant_id", "quotations.orders.tenant_id", "quotations.quotations.tenant_id",
    ];

    private static readonly string[] SalesPermissions =
    [
        "storage.file.upload", "storage.file.read", "tenancy.settings.read", "tenancy.settings.update", "catalog.product.read",
        "catalog.product.manage", "customers.customer.read", "customers.customer.manage", "companies.company.read",
        "companies.company.manage", "quotations.quotation.read", "quotations.quotation.manage", "quotations.order.read",
        "quotations.order.manage", "pos.register.operate", "pos.register.read", "pos.sale.create", "pos.sale.read",
    ];

    /// <summary>Por las APIs de cada módulo: una empresa facturadora, un producto, un cliente, una cotización enviada y el pedido que
    /// nació de ella con un comprobante de pago (con copia pública), una caja con una venta pagada, y los dos archivos del logo.</summary>
    private static async Task SeedSalesAsync(QepApiFactory factory, Buckets buckets, Guid tenantId, Guid ownerId)
    {
        var ct = TestContext.Current.CancellationToken;
        await EnableAsync(factory, tenantId, TenantModuleKeys.Pos);
        await UploadLogoAndAbandonedUploadAsync(factory, buckets, tenantId, ownerId);
        using var owner = StubClient(factory, ownerId, tenantId, SalesPermissions);

        var departments = await owner.GetFromJsonAsync<List<JsonElement>>("/api/v1/departments", ct);
        var cities = await owner.GetFromJsonAsync<List<JsonElement>>(
            $"/api/v1/cities?departmentId={departments![0].GetProperty("id").GetGuid()}", ct);
        var cityId = cities![0].GetProperty("id").GetGuid();

        var accountNumber = $"{Random.Shared.Next(100000000, 999999999)}";
        var company = await ReadAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/companies",
            new
            {
                name = "QEP Comercial S.A.S.",
                bankAccounts = new[] { new { bankName = "Bancolombia", accountNumber, currency = "COP" } },
                taxId = $"901.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-2",
                country = "CO",
                documentType = "NIT",
                cityId,
                phone = "6015550000",
                email = "facturacion@qep.example.co",
                address = "Carrera 7 # 71-21",
            },
            ct));
        var product = await ReadAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name = "Vela de soja",
                gallery = Array.Empty<Guid>(),
                variants = new[] { new { id = (Guid?)null, code = "VS-1", pricing = new { prices = new Dictionary<string, decimal> { ["COP"] = 10_000m } } } },
            },
            ct));
        var variantId = product.GetProperty("variants")[0].GetProperty("id").GetGuid();
        var customerId = await TenantDeletionPendingDataTests.CreateCustomerAsync(owner, tenantId);

        var quotation = await ReadAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/quotations",
            new
            {
                clientId = customerId,
                validUntil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                paymentMethod = (string?)null,
                notes = (string?)null,
                parties = (object?)null,
                billingAccount = new { companyId = company.GetProperty("id").GetGuid(), bankName = "Bancolombia", accountNumber, currency = "COP" },
            },
            ct));
        var quotationId = quotation.GetProperty("id").GetGuid();
        await EnsureOkAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/quotations/{quotationId}/items", new { variantId, quantity = 1m }, ct));
        // «Marcar como enviada»: enviarla de verdad exige un canal de WhatsApp del tenant, que no es lo que esta prueba mira.
        await EnsureOkAsync(await owner.PostAsync($"/api/v1/tenants/{tenantId}/quotations/{quotationId}/mark-sent", null, ct));

        var proofFileId = await UploadPdfAsync(owner, buckets, tenantId, "proof.pdf", "%PDF-1.7\nproof");
        var order = await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/quotations/{quotationId}/order",
            new { notes = (string?)null, paymentProofs = new[] { new { fileId = proofFileId, amount = 10_000m } } },
            ct);
        await EnsureOkAsync(order);

        var session = await ReadAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/pos/sessions", new { companyId = (Guid?)null, openingFloat = 100_000m }, ct));
        var sale = await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/pos/sales",
            new
            {
                id = Guid.CreateVersion7(),
                cashSessionId = session.GetProperty("id").GetGuid(),
                lines = new[] { new { variantId, quantity = 1m, discountPercentage = 0m, expectedUnitPrice = 10_000m, expectedTaxPercentage = 0 } },
                payments = new[] { new { method = "Cash", tendered = 20_000m } },
            },
            ct);
        await EnsureOkAsync(sale);
    }

    /// <summary>Lo que <see cref="SeedPayrollContractsAndInventoryAsync"/> tiene que dejar.</summary>
    private static readonly string[] SeededPayrollAndInventoryTables =
    [
        "hr.employees.tenant_id", "hr.sites.tenant_id", "payroll.periods.tenant_id", "wms.warehouses.tenant_id",
        "wms.adjustments.tenant_id", "wms.stock_movements.tenant_id", "wms.stock_balances.tenant_id",
    ];

    private static readonly string[] PayrollAndInventoryPermissions =
    [
        "companies.company.read", "companies.company.manage", "catalog.product.read", "catalog.product.manage",
        HrPermissions.EmployeeRead, HrPermissions.EmployeeManage, HrPermissions.ContractRead, HrPermissions.ContractManage,
        HrPermissions.SettingsManage, PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage, WmsPermissions.WarehouseManage,
        WmsPermissions.OwnerManage, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentPropose, WmsPermissions.AdjustmentApprove,
    ];

    /// <summary>Por las APIs de cada módulo: una empresa de Companies con su sede y lugar de trabajo, un empleado con contrato cuyo PDF
    /// sube por la sesión de Hr al bucket privado, el periodo de nómina en curso, y una bodega con un ajuste contabilizado (ledger y
    /// saldos).</summary>
    private static async Task SeedPayrollContractsAndInventoryAsync(QepApiFactory factory, Buckets buckets, Guid tenantId, Guid ownerId)
    {
        var ct = TestContext.Current.CancellationToken;
        await EnableAsync(factory, tenantId, TenantModuleKeys.Hr);
        await EnableAsync(factory, tenantId, TenantModuleKeys.Payroll);
        await EnableAsync(factory, tenantId, TenantModuleKeys.Wms);
        using var owner = StubClient(factory, ownerId, tenantId, PayrollAndInventoryPermissions);
        var hr = $"/api/v1/tenants/{tenantId}/hr";

        var departments = await owner.GetFromJsonAsync<List<JsonElement>>("/api/v1/departments", ct);
        var cities = await owner.GetFromJsonAsync<List<JsonElement>>(
            $"/api/v1/cities?departmentId={departments![0].GetProperty("id").GetGuid()}", ct);
        var company = await ReadAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/companies",
            new
            {
                name = "Comercializadora QEP S.A.S.",
                bankAccounts = new[] { new { bankName = "Bancolombia", accountNumber = $"{Random.Shared.Next(100000000, 999999999)}", currency = "COP" } },
                chargesVat = true,
                taxId = $"901.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-2",
                country = "CO",
                documentType = "NIT",
                cityId = cities![0].GetProperty("id").GetGuid(),
                phone = "6045551234",
                email = "rrhh@qep.example.co",
                address = "Cra 50 # 10-20, Rionegro",
            },
            ct));
        var companyId = company.GetProperty("id").GetGuid();
        var site = await ReadAsync(await owner.PostAsJsonAsync(
            $"{hr}/sites", new { companyId, name = "Principal", address = (string?)null, cityId = (Guid?)null, compensationFund = "COMFAMA" }, ct));
        var workplace = await ReadAsync(await owner.PostAsJsonAsync(
            $"{hr}/workplaces",
            new { name = "Bodega", siteId = site.GetProperty("id").GetGuid(), ciiuCode = "4711", riskClass = "I", highRiskPension = false },
            ct));
        var area = await ReadAsync(await owner.PostAsJsonAsync($"{hr}/areas", new { name = "Operaciones" }, ct));
        var position = await ReadAsync(await owner.PostAsJsonAsync($"{hr}/positions", new { name = "Analista" }, ct));

        // El PDF del contrato: la sesión de subida de Hr, los bytes en el R2 simulado y el alta que lo nombra.
        var pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\ncontrato laboral");
        var upload = await ReadAsync(await owner.PostAsJsonAsync(
            $"{hr}/files/upload-session", new { fileName = "contrato.pdf", mimeType = "application/pdf", sizeBytes = pdf.Length }, ct));
        buckets.Private.Upload(new Uri(upload.GetProperty("uploadUrl").GetString()!).AbsolutePath.TrimStart('/'), pdf);
        await ReadAsync(await owner.PostAsJsonAsync(
            $"{hr}/employees",
            new Dictionary<string, object?>
            {
                ["firstName"] = "Ana",
                ["lastName"] = "Pérez",
                ["documentType"] = "CC",
                ["documentNumber"] = "1020304050",
                ["country"] = null,
                ["foreignPensionExempt"] = false,
                ["cityId"] = null,
                ["memberId"] = null,
                ["payment"] = null,
                ["contract"] = new Dictionary<string, object?>
                {
                    ["contract"] = new Dictionary<string, object?>
                    {
                        ["companyId"] = companyId,
                        ["contractType"] = "Employee",
                        ["duration"] = "Indefinite",
                        ["salaryType"] = "Monthly",
                        ["startDate"] = "2026-01-15",
                        ["endDate"] = null,
                        ["documentFileId"] = upload.GetProperty("fileId").GetGuid(),
                    },
                    ["salary"] = new Dictionary<string, object?> { ["amount"] = 2_500_000m, ["teleworker"] = false, ["acknowledgeBelowMinimum"] = false },
                    ["assignment"] = new Dictionary<string, object?>
                    {
                        ["positionId"] = position.GetProperty("id").GetGuid(),
                        ["areaId"] = area.GetProperty("id").GetGuid(),
                        ["workplaceId"] = workplace.GetProperty("id").GetGuid(),
                    },
                },
            },
            ct));

        // El periodo de nómina en curso (hoy es el del reloj fijo de Host: ver FixedTenantClock).
        await ReadAsync(await owner.PostAsync($"/api/v1/tenants/{tenantId}/payroll/companies/{companyId}/periods/ensure-current", null, ct));

        // La bodega: un bin, una variante del catálogo y un ajuste aprobado y contabilizado (ledger y saldos).
        var wms = $"/api/v1/tenants/{tenantId}/wms";
        var warehouse = await ReadAsync(await owner.PostAsJsonAsync($"{wms}/warehouses", new { code = "BOG", name = "Bodega Bogotá" }, ct));
        var warehouseId = warehouse.GetProperty("id").GetGuid();
        var zone = await ReadAsync(await owner.PostAsJsonAsync(
            $"{wms}/warehouses/{warehouseId}/locations",
            new LocationRequest(null, "A", "Zone", "Storage", false, false, null, null, null, 0, null),
            ct));
        var bin = await ReadAsync(await owner.PostAsJsonAsync(
            $"{wms}/warehouses/{warehouseId}/locations",
            new LocationRequest(zone.GetProperty("id").GetGuid(), "A-01", "Bin", "Picking", true, true, null, null, null, 0, null),
            ct));
        var product = await ReadAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name = "Vela de soja",
                gallery = Array.Empty<Guid>(),
                variants = new[] { new { id = (Guid?)null, code = "VS-1", pricing = new { prices = new Dictionary<string, decimal> { ["COP"] = 10_000m } } } },
            },
            ct));
        using var propose = new HttpRequestMessage(HttpMethod.Post, $"{wms}/adjustments")
        {
            Content = JsonContent.Create(new
            {
                warehouseId,
                ownerId = (Guid?)null,
                reason = "CountVariance",
                note = (string?)null,
                occurredAt = (DateTimeOffset?)null,
                lines = new[]
                {
                    new
                    {
                        locationId = bin.GetProperty("id").GetGuid(),
                        variantId = product.GetProperty("variants")[0].GetProperty("id").GetGuid(),
                        lotCode = (string?)null,
                        expirationDate = (DateOnly?)null,
                        status = "Available",
                        quantityDelta = 5m,
                        serials = (string[]?)null,
                    },
                },
                autoApprove = true,
            }),
        };
        propose.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var adjustment = await ReadAsync(await owner.SendAsync(propose, ct));
        await ReadAsync(await owner.PostAsJsonAsync(
            $"{wms}/adjustments/{adjustment.GetProperty("id").GetGuid()}/post",
            new { version = adjustment.GetProperty("version").GetInt64() },
            ct));
    }

    private static async Task<List<Guid>> MovementIdsAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM wms.stock_movements WHERE tenant_id = {tenantId} ORDER BY id")
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private static async Task EnsureOkAsync(HttpResponseMessage response) =>
        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>Un PDF disponible: la sesión de subida, los bytes en el R2 simulado y el cierre de la subida.</summary>
    private static async Task<Guid> UploadPdfAsync(HttpClient owner, Buckets buckets, Guid tenantId, string name, string content)
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = System.Text.Encoding.ASCII.GetBytes(content);
        var session = await ReadAsync(await owner.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/files",
            new { ownerId = Guid.NewGuid(), ownerType = "User", name, mimeType = "application/pdf", sizeBytes = bytes.Length },
            ct));
        buckets.Private.Upload(session.GetProperty("storageKey").GetString()!, bytes);
        var fileId = session.GetProperty("fileResourceId").GetGuid();
        var completed = await owner.PostAsync($"/api/v1/tenants/{tenantId}/files/{fileId}/complete", null, ct);
        Assert.True(completed.IsSuccessStatusCode, await completed.Content.ReadAsStringAsync(ct));
        return fileId;
    }

    /// <summary>Una pasada del worker, que en estas pruebas no corre solo.</summary>
    private static Task DrainAsync(QepApiFactory factory) =>
        ActivatorUtilities.CreateInstance<TenantDeletionWorker>(factory.Services)
            .DrainAsync(TestContext.Current.CancellationToken);

    // El worker de eliminación no corre solo: cada prueba decide si pasa (DrainAsync), o la que mira «Running» lo perdería a mitad.
    private static QepApiFactory Host(
        string connectionString, Action<IServiceCollection>? testServices = null, bool publicPaymentProofLinks = false) =>
        new(
            connectionString,
            operatorTenantId: OperatorTenantId,
            testServices: services =>
            {
                TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                // «Hoy» del tenant, fijo: con hoy en una segunda quincena (día 16 en adelante) y sin periodos, ensure-current no abre
                // ninguno (la primera quincena arranca el día 1 del mes siguiente, R-13) y, a fin de año, ese mes no tiene aún los valores
                // legales vigentes. La prueba del periodo de nómina fallaba según el día en que corría.
                services.RemoveAll<ITenantClock>();
                services.AddSingleton<ITenantClock>(new FixedTenantClock(new DateTimeOffset(2026, 11, 10, 15, 0, 0, TimeSpan.Zero)));
                testServices?.Invoke(services);
            },
            publicPaymentProofLinks: publicPaymentProofLinks);

    private sealed class FixedTenantClock(DateTimeOffset utcNow) : ITenantClock
    {
        public Task<TenantCalendar> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new TenantCalendar(utcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")));
    }

    private static HttpClient Client(QepApiFactory factory) =>
        StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, DeletePermissions);

    private static string Url(string path) => $"/api/v1/tenants/{OperatorTenantId}/operator/{path}";

    /// <summary>Inactiva la empresa y devuelve su slug.</summary>
    private static async Task<string> SuspendAsync(HttpClient client, Guid tenantId)
    {
        var response = await StatusAsync(client, tenantId, await IfMatchAsync(client, tenantId), "inactive", "cancellation");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return detail.GetProperty("slug").GetString()!;
    }

    /// <summary>Inactiva la empresa y pide su eliminación.</summary>
    private static async Task RequestDeletionAsync(HttpClient client, Guid tenantId)
    {
        var slug = await SuspendAsync(client, tenantId);
        var accepted = await DeleteAsync(client, tenantId, await IfMatchAsync(client, tenantId), slug);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
    }

    private static async Task<string> IfMatchAsync(HttpClient client, Guid tenantId) =>
        $"\"{(await DetailAsync(client, tenantId)).GetProperty("version").GetInt64()}\"";

    private static async Task<JsonElement> DetailAsync(HttpClient client, Guid tenantId) =>
        await client.GetFromJsonAsync<JsonElement>(Url($"tenants/{tenantId}"), TestContext.Current.CancellationToken);

    private static async Task<HttpResponseMessage> StatusAsync(
        HttpClient client, Guid tenantId, string ifMatch, string status, string reason)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url($"tenants/{tenantId}/status"))
        {
            Content = JsonContent.Create(new { status, reason, note = (string?)null }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>El <c>Failed</c> lo pone el proceso en segundo plano al agotar los intentos; aquí se deja a mano.</summary>
    private static async Task FailAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"UPDATE tenancy.tenant_deletions SET status = 'Failed', attempts = 3 WHERE tenant_id = {tenantId}",
            TestContext.Current.CancellationToken);
    }

    private static async Task<HttpResponseMessage> DeleteAsync(HttpClient client, Guid tenantId, string? ifMatch, string slug)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url($"tenants/{tenantId}/deletion"))
        {
            Content = JsonContent.Create(new { confirmationSlug = slug, note = "Empresa de pruebas" }),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task AddMembershipsAsync(
        QepApiFactory factory, params (Guid UserId, Guid TenantId, bool Removed)[] memberships)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var now = DateTimeOffset.UtcNow;
        foreach (var (userId, tenantId, removed) in memberships)
        {
            var id = new TenantId(tenantId);
            var membership = Membership.CreateActive(MembershipId.New(), userId, id, ["advisor"], "test", now);
            if (removed)
            {
                membership.Remove(await dbContext.Tenants.SingleAsync(tenant => tenant.Id == id, TestContext.Current.CancellationToken), now);
            }

            dbContext.Memberships.Add(membership);
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<long> AuditCountAsync(QepApiFactory factory, Guid tenantId, string action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.SqlQuery<long>(
                $"SELECT count(*) AS \"Value\" FROM audit.entries WHERE action = {action} AND tenant_id = {tenantId}")
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }
}
