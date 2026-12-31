using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using static Modules.Tenancy.IntegrationTests.TenantModulesApiTests;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// La consola de operador de punta a punta (spec 2026-10-08) con el stub de desarrollo. El tenant
/// operador es simulado (sin fila en tenancy.tenants): el stub no le enmascara módulos y el filtro
/// de operador lo reconoce por configuración. Los tenants administrados sí se registran por la API.
/// </summary>
public sealed class OperatorConsoleApiTests
{
    private static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000c0de");

    private static readonly string[] AllOperatorPermissions =
        ["operator.tenants.read", "operator.modules.manage", "operator.tenants.manage"];

    // CA1861: el cuerpo del rol personalizado va en un campo, no como matriz literal.
    private static readonly string[] OnlyTenantsRead = ["operator.tenants.read"];

    [Fact]
    public async Task TheStubKeepsOperatorPermissionsOnlyInTheOperatorTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var otherTenantId = Guid.CreateVersion7();
        using var inOperator = StubClient(
            factory, Guid.CreateVersion7(), OperatorTenantId, "operator.tenants.read", "tenancy.settings.read");
        using var elsewhere = StubClient(
            factory, Guid.CreateVersion7(), otherTenantId, "operator.tenants.read", "tenancy.settings.read");

        Assert.Contains("operator.tenants.read", await EffectivePermissionsAsync(inOperator, OperatorTenantId));
        Assert.Equal(["tenancy.settings.read"], await EffectivePermissionsAsync(elsewhere, otherTenantId));
    }

    // Spec 2026-10-08 §2: en el stub el filtro corre siempre, también cuando el tenant tiene fila y
    // pasa por el enmascarado de módulos.
    [Fact]
    public async Task TheStubDropsOperatorPermissionsInARegisteredNonOperatorTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(factory, ownerId, tenantId, "operator.tenants.read", "tenancy.settings.read");

        var permissions = await EffectivePermissionsAsync(client, tenantId);

        Assert.DoesNotContain("operator.tenants.read", permissions);
        Assert.Contains("tenancy.settings.read", permissions);
    }

    // Spec «Errores y casos borde»: sin la clave, nadie es operador.
    [Fact]
    public async Task WithoutAnOperatorConfiguredTheStubDropsThemEverywhere()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, AllOperatorPermissions);

        Assert.Empty(await EffectivePermissionsAsync(client, OperatorTenantId));
    }

    // Spec 2026-10-08 §2 + D11 (decisión P1 del plan): permissions nunca trae operator.*; roles[]
    // lo oculta fuera del tenant operador.
    [Fact]
    public async Task TheCatalogNeverOffersOperatorCheckboxesAndHidesThemFromOtherAdmins()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var otherTenantId = Guid.CreateVersion7();

        var inOperator = await CatalogAsync(factory, OperatorTenantId);
        var elsewhere = await CatalogAsync(factory, otherTenantId);

        Assert.DoesNotContain(inOperator.Permissions, p => p.Permission.StartsWith("operator.", StringComparison.Ordinal));
        Assert.DoesNotContain(elsewhere.Permissions, p => p.Permission.StartsWith("operator.", StringComparison.Ordinal));
        Assert.Contains("operator.tenants.read", inOperator.Roles.Single(r => r.Role == "admin").Permissions);
        Assert.DoesNotContain(elsewhere.Roles.Single(r => r.Role == "admin").Permissions,
            p => p.StartsWith("operator.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheRolesListHidesOperatorPermissionsOutsideTheOperatorTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var otherTenantId = Guid.CreateVersion7();

        Assert.Contains("operator.modules.manage", (await AdminRoleAsync(factory, OperatorTenantId)).Permissions);
        Assert.DoesNotContain((await AdminRoleAsync(factory, otherTenantId)).Permissions,
            p => p.StartsWith("operator.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACustomRoleCannotCarryOperatorPermissionsEvenInTheOperatorTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, "advisorship.roles.manage");

        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{OperatorTenantId}/authorization/roles",
            new { key = "operador", displayName = "Operador", description = "", permissions = OnlyTenantsRead },
            TestContext.Current.CancellationToken);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "authorization.role.permission_operator_only");
    }

    // Spec 2026-10-08 §4: el stub consulta el estado con ITenantDirectory, no con ITenantModules.
    [Fact]
    public async Task TheStubEmitsNoTenantClaimForASuspendedTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(factory, ownerId, tenantId, "tenancy.settings.read");
        Assert.Contains("tenancy.settings.read", await EffectivePermissionsAsync(client, tenantId));

        await SetTenantStatusAsync(factory, tenantId, suspend: true);

        var me = await client.GetAsync($"/api/v1/tenants/{tenantId}/authorization/me", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, me.StatusCode);
        var modules = await client.GetAsync($"/api/v1/tenants/{tenantId}/modules", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, modules.StatusCode);
    }

    // Por el agregado, igual que en RealAuthenticationApiTests (cada clase de pruebas lleva sus helpers).
    internal static async Task SetTenantStatusAsync(QepApiFactory factory, Guid tenantId, bool suspend)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new TenantId(tenantId);
        var tenant = await dbContext.Tenants.SingleAsync(value => value.Id == id, TestContext.Current.CancellationToken);
        if (suspend)
        {
            tenant.Suspend(ChangeReason.Nonpayment, DateTimeOffset.UtcNow);
        }
        else
        {
            tenant.Reactivate(ChangeReason.Correction, DateTimeOffset.UtcNow);
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<CatalogPayload> CatalogAsync(QepApiFactory factory, Guid tenantId)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), tenantId, "advisorship.read");
        var catalog = await client.GetFromJsonAsync<CatalogPayload>(
            $"/api/v1/tenants/{tenantId}/authorization/catalog", TestContext.Current.CancellationToken);
        Assert.NotNull(catalog);
        return catalog;
    }

    private static async Task<RolePayload> AdminRoleAsync(QepApiFactory factory, Guid tenantId)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), tenantId, "advisorship.read");
        var roles = await client.GetFromJsonAsync<List<RolePayload>>(
            $"/api/v1/tenants/{tenantId}/authorization/roles", TestContext.Current.CancellationToken);
        Assert.NotNull(roles);
        return roles.Single(role => role.Role == "admin");
    }

    internal static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(TestContext.Current.CancellationToken);
        Assert.Equal(code, problem?.Code);
    }

    private sealed record CatalogPayload(string CatalogVersion, List<CatalogRole> Roles, List<CatalogPermission> Permissions);
    private sealed record CatalogRole(string Role, string[] Permissions);
    private sealed record CatalogPermission(string Permission);
    private sealed record RolePayload(string Role, string[] Permissions);
    internal sealed record ProblemPayload(string Code);

    [Fact]
    public async Task AnOperatorListsTenantsWithTheSummaryAndSearches()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (first, _) = await RegisterAsync(factory);
        await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        var all = await GetOkAsync<TenantPagePayload>(client, Url("tenants"));
        Assert.Equal(2, all.Total);
        Assert.Equal(new SummaryPayload(2, 0, 0), all.Summary);
        Assert.All(all.Items, item => Assert.Equal((7, 29, "Active", false), (item.ActiveModules, item.TotalModules, item.Status, item.IsOperator)));

        var slug = (await GetOkAsync<DetailPayload>(client, Url($"tenants/{first}"))).Slug;
        var searched = await GetOkAsync<TenantPagePayload>(client, Url($"tenants?search={slug}"));
        Assert.Equal(first, Assert.Single(searched.Items).TenantId);
        Assert.Equal(1, searched.Total);
        Assert.Equal(2, searched.Summary.Total);   // el resumen no se filtra

        // Review Focus 2: el comodín es literal.
        Assert.Equal(0, (await GetOkAsync<TenantPagePayload>(client, Url("tenants?search=%25"))).Total);
        // Review Focus 4: más allá de la última página, vacío con el total intacto.
        var beyond = await GetOkAsync<TenantPagePayload>(client, Url("tenants?page=5&pageSize=1"));
        Assert.Empty(beyond.Items);
        Assert.Equal(2, beyond.Total);
    }

    // Contrato con la SPA (se construye en paralelo): nombres exactos de §5.
    [Fact]
    public async Task TheDetailJsonMatchesTheContract()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        using var json = System.Text.Json.JsonDocument.Parse(
            await client.GetStringAsync(Url($"tenants/{tenantId}"), TestContext.Current.CancellationToken));
        var root = json.RootElement;
        Assert.Equal(
            ["tenantId", "slug", "displayName", "createdAt", "status", "statusChangedAt", "statusReason", "version", "isOperator", "modules", "providers", "workspaceCreation", "deletion"],
            root.EnumerateObject().Select(property => property.Name));
        Assert.Equal(
            ["key", "status", "since", "lastReason"],
            root.GetProperty("providers")[0].EnumerateObject().Select(property => property.Name));
        var pos = root.GetProperty("modules")[6];
        Assert.Equal(
            ["key", "status", "enabled", "dependencies", "since", "source", "lastReason", "hiddenInMenu"],
            pos.EnumerateObject().Select(property => property.Name));
        Assert.False(pos.GetProperty("hiddenInMenu").GetBoolean());
        Assert.Equal("none", pos.GetProperty("status").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, pos.GetProperty("since").ValueKind);
        Assert.Equal("Active", root.GetProperty("status").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task AnUnknownTargetIsNotFoundForTheOperator()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        using var client = OperatorClient(factory);

        await AssertProblemAsync(
            await client.GetAsync(Url($"tenants/{Guid.CreateVersion7()}"), TestContext.Current.CancellationToken),
            HttpStatusCode.NotFound, "tenancy.tenant.not_found");
    }

    // Spec «Errores y casos borde»: el permiso inyectado por X-Permissions en otro tenant no alcanza.
    [Fact]
    public async Task ANonOperatorTenantIsForbiddenEvenWithThePermissionInjected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var otherTenantId = Guid.CreateVersion7();
        using var client = StubClient(factory, Guid.CreateVersion7(), otherTenantId, AllOperatorPermissions);

        var response = await client.GetAsync(
            $"/api/v1/tenants/{otherTenantId}/operator/tenants", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Doble capa: la política pasa (el claim es el operador) y el handler ve que la ruta no coincide.
    [Fact]
    public async Task TheRouteTenantMustMatchTheClaim()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        using var client = OperatorClient(factory);

        await AssertProblemAsync(
            await client.GetAsync($"/api/v1/tenants/{Guid.CreateVersion7()}/operator/tenants", TestContext.Current.CancellationToken),
            HttpStatusCode.Forbidden, "authorization.denied");
    }

    [Fact]
    public async Task OutOfRangePagingIsUnprocessable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        using var client = OperatorClient(factory);

        await AssertProblemAsync(
            await client.GetAsync(Url("tenants?pageSize=0"), TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
    }

    [Fact]
    public async Task DeactivatingReportingWritesRowHistoryAndAuditAndMasksOnTheNextRequest()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var operatorClient = OperatorClient(factory);
        using var member = StubClient(factory, ownerId, tenantId, "reporting.all_advisors.read", "tenancy.settings.read");
        Assert.Contains("reporting.all_advisors.read", await EffectivePermissionsAsync(member, tenantId));

        var detail = await PostChangesAsync(operatorClient, tenantId, "cancellation", "No lo usan", ("reporting", "inactive"));

        var reporting = detail.Modules.Single(module => module.Key == "reporting");
        Assert.Equal(("inactive", false, "cancellation"), (reporting.Status, reporting.Enabled, reporting.LastReason));
        Assert.DoesNotContain("reporting.all_advisors.read", await EffectivePermissionsAsync(member, tenantId));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            var id = new TenantId(tenantId);
            var change = await dbContext.TenantChanges.AsNoTracking().SingleAsync(value => value.TenantId == id, TestContext.Current.CancellationToken);
            Assert.Equal(("active", "inactive", "No lo usan"), (change.FromStatus, change.ToStatus, change.Note));
            var audited = await dbContext.Database.SqlQuery<string>(
                $"SELECT changed_fields::text AS \"Value\" FROM audit.entries WHERE action = 'tenancy.tenant_modules.changed' AND tenant_id = {tenantId}")
                .SingleAsync(TestContext.Current.CancellationToken);
            Assert.Contains("reporting:active->inactive", audited, StringComparison.Ordinal);
        }

        await PostChangesAsync(operatorClient, tenantId, "courtesy", null, ("reporting", "active"));
        Assert.Contains("reporting.all_advisors.read", await EffectivePermissionsAsync(member, tenantId));
    }

    [Fact]
    public async Task AnInconsistentBatchIsRejectedAndChangesNothing()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        await AssertProblemAsync(
            await client.PostAsJsonAsync(Url($"tenants/{tenantId}/modules/changes"),
                new { changes = new[] { new { key = "customers", status = "inactive" } }, reason = "cancellation" },
                TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "tenancy.modules.inconsistent_dependencies");
        var detail = await GetOkAsync<DetailPayload>(client, Url($"tenants/{tenantId}"));
        Assert.All(detail.Modules.Where(module => module.Key is not ("pos" or "messaging" or "pipeline" or "automations" or "suppliers" or "billing" or "developer" or "loans" or "store" or "ai" or "copilot" or "support" or "purchases" or "wholesale" or "hr" or "payroll" or "scheduling" or "wms" or "projects" or "coordinadora" or "invoicing" or "restaurant")), module => Assert.Equal("active", module.Status));
    }

    [Fact]
    public async Task ActivatingPosCreatesTheRowFromTheConsole()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        var pos = (await PostChangesAsync(client, tenantId, "contract", null, ("pos", "active")))
            .Modules.Single(module => module.Key == "pos");

        Assert.Equal(("active", true, "operator"), (pos.Status, pos.Enabled, pos.Source));
    }

    // Spec 2026-12-05: esconder Catálogo del menú no lo apaga y se ve en el detalle y en GET /modules.
    [Fact]
    public async Task HidingCatalogFromTheMenuShowsInTheDetailAndInTheModulesAndKeepsItEnabled()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        using var member = StubClient(factory, ownerId, tenantId, "tenancy.settings.read");

        var response = await client.PostAsJsonAsync(
            Url($"tenants/{tenantId}/modules/catalog/menu-visibility"), new { hidden = true }, TestContext.Current.CancellationToken);

        var catalog = (await ReadDetailAsync(response)).Modules.Single(module => module.Key == "catalog");
        Assert.Equal((true, true, "active"), (catalog.HiddenInMenu, catalog.Enabled, catalog.Status));
        var modules = await member.GetFromJsonAsync<System.Text.Json.JsonElement>(
            $"/api/v1/tenants/{tenantId}/modules", TestContext.Current.CancellationToken);
        var served = modules.GetProperty("modules").EnumerateArray().Single(module => module.GetProperty("key").GetString() == "catalog");
        Assert.True(served.GetProperty("hiddenInMenu").GetBoolean());
        Assert.True(served.GetProperty("enabled").GetBoolean());
        Assert.All(
            modules.GetProperty("modules").EnumerateArray().Where(module => module.GetProperty("key").GetString() != "catalog"),
            module => Assert.False(module.GetProperty("hiddenInMenu").GetBoolean()));
    }

    [Fact]
    public async Task ARequestWithoutHiddenIsValidationFailedOnTheHiddenField()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        using var content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync(
            Url($"tenants/{tenantId}/modules/catalog/menu-visibility"), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("hidden", out _));
    }

    [Fact]
    public async Task OnlyCatalogCanBeHiddenFromTheMenu()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        await AssertProblemAsync(
            await client.PostAsJsonAsync(
                Url($"tenants/{tenantId}/modules/orders/menu-visibility"), new { hidden = true }, TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "tenancy.modules.menu_hiding_not_supported");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(
                Url($"tenants/{tenantId}/modules/not-a-module/menu-visibility"), new { hidden = true }, TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "tenancy.modules.menu_hiding_not_supported");
    }

    [Fact]
    public async Task ChangingMenuVisibilityNeedsModulesManage()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, "operator.tenants.read");

        var response = await client.PostAsJsonAsync(
            Url($"tenants/{tenantId}/modules/catalog/menu-visibility"), new { hidden = true }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Spec 2026-12-05: repetir el valor responde 200 sin escribir una segunda auditoría.
    [Fact]
    public async Task RepeatingTheSameVisibilityWritesNoSecondAuditRow()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        var url = Url($"tenants/{tenantId}/modules/catalog/menu-visibility");

        await ReadDetailAsync(await client.PostAsJsonAsync(url, new { hidden = true }, TestContext.Current.CancellationToken));
        var again = await ReadDetailAsync(await client.PostAsJsonAsync(url, new { hidden = true }, TestContext.Current.CancellationToken));

        Assert.True(again.Modules.Single(module => module.Key == "catalog").HiddenInMenu);
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var audited = await dbContext.Database.SqlQuery<string>(
            $"SELECT action AS \"Value\" FROM audit.entries WHERE action IN ('tenancy.module.menu_hidden','tenancy.module.menu_shown') AND tenant_id = {tenantId}")
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["tenancy.module.menu_hidden"], audited);
        var id = new TenantId(tenantId);
        var changes = await dbContext.TenantChanges.AsNoTracking()
            .CountAsync(value => value.TenantId == id, TestContext.Current.CancellationToken);
        Assert.Equal(0, changes);
    }

    [Theory]
    [InlineData("""{"changes":[{"key":"inventory","status":"active"}],"reason":"contract"}""")]
    [InlineData("""{"changes":[null],"reason":"contract"}""")]
    [InlineData("""{"changes":[{"key":"POS","status":"active"}],"reason":"contract"}""")]
    public async Task AnUnknownShapeIsValidationFailedNot500(string body)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        await AssertProblemAsync(
            await client.PostAsync(Url($"tenants/{tenantId}/modules/changes"), content, TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
    }

    [Fact]
    public async Task ReadingIsNotEnoughToChangeModules()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, "operator.tenants.read");

        var response = await client.PostAsJsonAsync(Url($"tenants/{tenantId}/modules/changes"),
            new { changes = new[] { new { key = "pos", status = "active" } }, reason = "contract" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Review Focus 3: A activa quotations y B desactiva customers a la vez. Cualquiera sea el orden,
    // uno gana y el otro choca con la regla; nunca queda quotations activo sin customers.
    [Fact]
    public async Task TwoConcurrentBatchesLeaveAConsistentState()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var first = OperatorClient(factory);
        using var second = OperatorClient(factory);
        await PostChangesAsync(first, tenantId, "cancellation", null, ("quotations", "inactive"), ("orders", "inactive"), ("shopify", "inactive"));

        var responses = await Task.WhenAll(
            first.PostAsJsonAsync(Url($"tenants/{tenantId}/modules/changes"),
                new { changes = new[] { new { key = "quotations", status = "active" } }, reason = "contract" }, TestContext.Current.CancellationToken),
            second.PostAsJsonAsync(Url($"tenants/{tenantId}/modules/changes"),
                new { changes = new[] { new { key = "customers", status = "inactive" } }, reason = "cancellation" }, TestContext.Current.CancellationToken));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.UnprocessableEntity));
        var modules = (await GetOkAsync<DetailPayload>(first, Url($"tenants/{tenantId}"))).Modules.ToDictionary(module => module.Key);
        Assert.False(modules["quotations"].Status == "active" && modules["customers"].Status != "active");
    }

    [Fact]
    public async Task SuspendingRequiresIfMatchAndAFreshVersion()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        await AssertProblemAsync(await PostStatusAsync(client, tenantId, null, "inactive", "nonpayment"),
            (HttpStatusCode)428, "precondition.if_match_required");
        await AssertProblemAsync(await PostStatusAsync(client, tenantId, "\"9\"", "inactive", "nonpayment"),
            HttpStatusCode.PreconditionFailed, "concurrency.conflict");
    }

    // §4 y criterio 5: inactivar corta todo, reactivar deja los módulos como estaban (D8).
    [Fact]
    public async Task SuspendingCutsTheTenantAndReactivatingKeepsItsModules()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        using var member = StubClient(factory, ownerId, tenantId, "tenancy.settings.read");

        var suspended = await ReadDetailAsync(await PostStatusAsync(client, tenantId, "\"1\"", "inactive", "nonpayment"));
        Assert.Equal(("Suspended", 2L, "nonpayment"), (suspended.Status, suspended.Version, suspended.StatusReason));
        Assert.NotNull(suspended.StatusChangedAt);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.GetAsync($"/api/v1/tenants/{tenantId}/authorization/me", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(1, (await GetOkAsync<TenantPagePayload>(client, Url("tenants"))).Summary.Inactive);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var audited = await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.SqlQuery<string>(
                $"SELECT changed_fields::text AS \"Value\" FROM audit.entries WHERE action = 'tenancy.tenant.status_changed' AND tenant_id = {tenantId}")
                .SingleAsync(TestContext.Current.CancellationToken);
            Assert.Contains("status:Active->Suspended", audited, StringComparison.Ordinal);
        }

        var reactivated = await ReadDetailAsync(await PostStatusAsync(client, tenantId, "\"2\"", "active", "correction"));
        Assert.Equal(("Active", 3L), (reactivated.Status, reactivated.Version));
        Assert.Equal(7, reactivated.Modules.Count(module => module.Status == "active"));
        Assert.Contains("tenancy.settings.read", await EffectivePermissionsAsync(member, tenantId));
    }

    [Fact]
    public async Task TheOperatorTenantCannotBeSuspended()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        using var client = OperatorClient(factory);

        await AssertProblemAsync(await PostStatusAsync(client, OperatorTenantId, "\"1\"", "inactive", "nonpayment"),
            HttpStatusCode.UnprocessableEntity, "tenancy.tenant.operator_cannot_be_suspended");
    }

    [Fact]
    public async Task TheHistoryGroupsByBatchNewestFirstAndFiltersByModule()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        var (_, actorId) = await RegisterAsync(factory);   // un usuario que existe, para resolver su correo
        using var client = OperatorClient(factory, actorId);

        await PostChangesAsync(client, tenantId, "cancellation", null, ("customers", "inactive"), ("quotations", "inactive"), ("orders", "inactive"), ("shopify", "inactive"));
        await PostChangesAsync(client, tenantId, "courtesy", "Prueba de un mes", ("pos", "active"));
        await ReadDetailAsync(await PostStatusAsync(client, tenantId, "\"1\"", "inactive", "nonpayment"));

        var all = await GetOkAsync<HistoryPayload>(client, Url($"tenants/{tenantId}/history"));
        Assert.Equal(3, all.Total);
        Assert.Equal(["tenant_status", "module", "module"], all.Items.Select(batch => batch.Kind));
        Assert.Equal(["customers", "quotations", "orders", "shopify"], all.Items[2].Changes.Select(change => change.ModuleKey));
        Assert.NotNull(all.Items[0].ActorEmail);
        Assert.Equal(actorId, all.Items[0].ActorUserId);

        var pos = await GetOkAsync<HistoryPayload>(client, Url($"tenants/{tenantId}/history?module=pos"));
        Assert.Equal(("Prueba de un mes", "courtesy"), (Assert.Single(pos.Items).Note, pos.Items[0].Reason));

        // Review Focus 4: más allá de la última página.
        var beyond = await GetOkAsync<HistoryPayload>(client, Url($"tenants/{tenantId}/history?page=4&pageSize=1"));
        Assert.Empty(beyond.Items);
        Assert.Equal(3, beyond.Total);
    }

    [Fact]
    public async Task AnUnknownModuleFilterOrAnOverflowingPageIsUnprocessable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        await AssertProblemAsync(
            await client.GetAsync(Url($"tenants/{tenantId}/history?module=inventory"), TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        await AssertProblemAsync(
            await client.GetAsync(Url($"tenants/{tenantId}/history?page={int.MaxValue}&pageSize=100"), TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
    }

    // Plan 2026-10-21, Task 3 (D2): un tenant nuevo no tiene fila de proveedor, y el detalle igual la lista.
    [Fact]
    public async Task TheDetailListsZenviaAsNeverEnabledForANewTenant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        var detail = await GetOkAsync<DetailPayload>(client, Url($"tenants/{tenantId}"));

        Assert.Equal([new ProviderPayload("zenvia", "none", null, null)], detail.Providers);
    }

    [Fact]
    public async Task TheOperatorEnablesAndDisablesZenvia()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);

        var enabled = Assert.Single((await PostProviderAsync(client, tenantId, "active", "contract", "Contrato firmado")).Providers);
        Assert.Equal(("zenvia", "active", "contract"), (enabled.Key, enabled.Status, enabled.LastReason));
        Assert.NotNull(enabled.Since);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            var id = new TenantId(tenantId);
            var row = await dbContext.TenantProviders.AsNoTracking().SingleAsync(value => value.TenantId == id, TestContext.Current.CancellationToken);
            Assert.Equal(("zenvia", TenantModuleStatus.Active), (row.ProviderKey, row.Status));
            var audited = await dbContext.Database.SqlQuery<string>(
                $"SELECT changed_fields::text AS \"Value\" FROM audit.entries WHERE action = 'tenancy.tenant_providers.changed' AND tenant_id = {tenantId}")
                .SingleAsync(TestContext.Current.CancellationToken);
            Assert.Contains("zenvia:none->active", audited, StringComparison.Ordinal);
            Assert.Contains("reason:contract", audited, StringComparison.Ordinal);
        }

        var disabled = Assert.Single((await PostProviderAsync(client, tenantId, "inactive", "nonpayment", null)).Providers);
        Assert.Equal(("inactive", "nonpayment"), (disabled.Status, disabled.LastReason));

        // Review Focus 2 y 3: lo que no cambia nada o el motivo de la otra dirección es 422 con código.
        await AssertProblemAsync(await SendProviderAsync(client, tenantId, "inactive", "cancellation"),
            HttpStatusCode.UnprocessableEntity, "tenancy.providers.no_changes");
        await AssertProblemAsync(await SendProviderAsync(client, tenantId, "active", "nonpayment"),
            HttpStatusCode.UnprocessableEntity, "tenancy.providers.reason_not_allowed");
    }

    [Theory]
    [InlineData("""{"provider":"whatsapp-cloud","status":"active","reason":"contract"}""")]
    [InlineData("""{"provider":"zenvia","status":"on","reason":"contract"}""")]
    [InlineData("""{"provider":"zenvia","status":"active"}""")]
    public async Task AnUnknownProviderShapeIsValidationFailedNot500(string body)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        await AssertProblemAsync(
            await client.PostAsync(Url($"tenants/{tenantId}/providers/changes"), content, TestContext.Current.CancellationToken),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
    }

    [Fact]
    public async Task TheHistoryShowsTheProviderBatch()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        await PostProviderAsync(client, tenantId, "active", "contract", "Contrato firmado");

        var history = await GetOkAsync<HistoryPayload>(client, Url($"tenants/{tenantId}/history"));

        var batch = Assert.Single(history.Items);
        Assert.Equal(("provider", "contract", "Contrato firmado"), (batch.Kind, batch.Reason, batch.Note));
        Assert.Equal(new ChangePayload(null, null, "active", "zenvia"), Assert.Single(batch.Changes));
    }

    // Review Focus 4: el filtro por módulo no trae lotes de proveedor, como no trae los de estado.
    [Fact]
    public async Task TheModuleFilterLeavesProviderBatchesOut()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = OperatorClient(factory);
        await PostChangesAsync(client, tenantId, "cancellation", null, ("reporting", "inactive"));
        await PostProviderAsync(client, tenantId, "active", "contract", null);

        Assert.Equal(2, (await GetOkAsync<HistoryPayload>(client, Url($"tenants/{tenantId}/history"))).Total);
        var catalog = await GetOkAsync<HistoryPayload>(client, Url($"tenants/{tenantId}/history?module=catalog"));
        Assert.Equal(0, catalog.Total);
        Assert.Empty(catalog.Items);
        var reporting = await GetOkAsync<HistoryPayload>(client, Url($"tenants/{tenantId}/history?module=reporting"));
        Assert.Equal("module", Assert.Single(reporting.Items).Kind);
    }

    // Spec «Errores y casos borde»: el permiso inyectado por X-Permissions en otro tenant no alcanza.
    [Fact]
    public async Task ANonOperatorTenantCannotChangeProviders()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        var otherTenantId = Guid.CreateVersion7();
        using var client = StubClient(factory, Guid.CreateVersion7(), otherTenantId, AllOperatorPermissions);

        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{otherTenantId}/operator/tenants/{tenantId}/providers/changes",
            new { provider = "zenvia", status = "active", reason = "contract", note = (string?)null },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var id = new TenantId(tenantId);
        Assert.False(await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().TenantProviders
            .AnyAsync(value => value.TenantId == id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadingIsNotEnoughToChangeProviders()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: OperatorTenantId);
        var (tenantId, _) = await RegisterAsync(factory);
        using var client = StubClient(factory, Guid.CreateVersion7(), OperatorTenantId, "operator.tenants.read");

        Assert.Equal(HttpStatusCode.Forbidden, (await SendProviderAsync(client, tenantId, "active", "contract")).StatusCode);
    }

    private static Task<HttpResponseMessage> SendProviderAsync(
        HttpClient client, Guid tenantId, string status, string reason, string? note = null) =>
        client.PostAsJsonAsync(
            Url($"tenants/{tenantId}/providers/changes"),
            new { provider = "zenvia", status, reason, note },
            TestContext.Current.CancellationToken);

    private static async Task<DetailPayload> PostProviderAsync(
        HttpClient client, Guid tenantId, string status, string reason, string? note) =>
        await ReadDetailAsync(await SendProviderAsync(client, tenantId, status, reason, note));

    private static async Task<HttpResponseMessage> PostStatusAsync(
        HttpClient client, Guid tenantId, string? ifMatch, string status, string reason)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url($"tenants/{tenantId}/status"))
        {
            Content = JsonContent.Create(new { status, reason, note = (string?)null }),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<DetailPayload> ReadDetailAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<DetailPayload>(TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        return detail;
    }

    private static async Task<DetailPayload> PostChangesAsync(
        HttpClient client, Guid tenantId, string reason, string? note, params (string Key, string Status)[] changes)
    {
        var response = await client.PostAsJsonAsync(
            Url($"tenants/{tenantId}/modules/changes"),
            new { changes = changes.Select(change => new { key = change.Key, status = change.Status }).ToArray(), reason, note },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<DetailPayload>(TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        return detail;
    }

    private static HttpClient OperatorClient(QepApiFactory factory, Guid? subjectId = null) =>
        StubClient(factory, subjectId ?? Guid.CreateVersion7(), OperatorTenantId, AllOperatorPermissions);

    private static string Url(string path) => $"/api/v1/tenants/{OperatorTenantId}/operator/{path}";

    private static async Task<T> GetOkAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body;
    }

    private sealed record TenantPagePayload(List<TenantItemPayload> Items, int Total, int Page, int PageSize, SummaryPayload Summary);
    private sealed record TenantItemPayload(Guid TenantId, string Slug, string DisplayName, string Status, DateTimeOffset CreatedAt, int ActiveModules, int TotalModules, bool IsOperator);
    private sealed record SummaryPayload(int Total, int WithoutModules, int Inactive);
    private sealed record DetailPayload(Guid TenantId, string Slug, string DisplayName, DateTimeOffset CreatedAt, string Status, DateTimeOffset? StatusChangedAt, string? StatusReason, long Version, bool IsOperator, List<ModulePayload> Modules, List<ProviderPayload> Providers);
    private sealed record ProviderPayload(string Key, string Status, DateTimeOffset? Since, string? LastReason);
    private sealed record ModulePayload(string Key, string Status, bool Enabled, string[] Dependencies, DateTimeOffset? Since, string? Source, string? LastReason, bool HiddenInMenu = false);
    private sealed record HistoryPayload(List<BatchPayload> Items, int Total, int Page, int PageSize);
    private sealed record BatchPayload(Guid BatchId, string Kind, DateTimeOffset OccurredAt, Guid ActorUserId, string? ActorEmail, string Reason, string? Note, List<ChangePayload> Changes);
    private sealed record ChangePayload(string? ModuleKey, string? FromStatus, string ToStatus, string? ProviderKey);
}
