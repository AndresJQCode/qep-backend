using System.Net;
using System.Net.Http.Json;
using Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Authorization.Domain;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Módulos por tenant de punta a punta (spec 2026-10-07): lo que deja el signup, el enmascarado del
/// stub sobre un tenant con fila y el endpoint <c>/modules</c>. Corre con el stub de desarrollo; la
/// cookie real va en <c>RealAuthenticationApiTests</c>.
/// </summary>
public sealed class TenantModulesApiTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    // OwnTenancyHost y no el pool: esta fábrica fija operador y stub de auth, y un par del pool tiene un solo host.
    // Es la prueba de que EF ordena el INSERT de tenants antes que el de tenant_modules: los dos
    // salen del mismo SaveChangesAsync de TenantRegistrationService, y sin la FK en el modelo el
    // orden no estaría garantizado (23503).
    [Fact]
    public async Task SignupStoresTheDefaultModules()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (tenantId, _) = await RegisterAsync(factory);

        Assert.Equal(
            [
                ("catalog", "signup"), ("companies", "signup"), ("customers", "signup"),
                ("orders", "signup"), ("quotations", "signup"), ("reporting", "signup"), ("shopify", "signup"),
            ],
            await RowsAsync(factory, tenantId));
    }

    [Fact]
    public async Task SignupWithTheSwitchOffStoresNoModule()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), grantDefaultModulesOnSignup: false);

        var (tenantId, _) = await RegisterAsync(factory);

        Assert.Empty(await RowsAsync(factory, tenantId));
    }

    // Criterio de "Cuándo el stub enmascara": con fila en tenancy.tenants, enmascara.
    [Fact]
    public async Task TheStubMasksARegisteredTenant()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(factory, ownerId, tenantId, "catalog.product.read", "tenancy.settings.read");
        Assert.Contains("catalog.product.read", await EffectivePermissionsAsync(client, tenantId));

        await DisableAsync(factory, tenantId, TenantModuleKeys.Catalog);

        var permissions = await EffectivePermissionsAsync(client, tenantId);
        Assert.DoesNotContain("catalog.product.read", permissions);
        Assert.Contains("tenancy.settings.read", permissions);
    }

    [Fact]
    public async Task WithTheSwitchOffTheOwnerOnlyKeepsCorePermissions()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), grantDefaultModulesOnSignup: false);
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(
            factory, ownerId, tenantId, "tenancy.settings.read", "catalog.product.read", "quotations.quotation.read");

        Assert.Equal(["tenancy.settings.read"], await EffectivePermissionsAsync(client, tenantId));
    }

    // Sin fila (tenant simulado): no enmascara, para no romper las suites que nunca registran tenant.
    [Fact]
    public async Task TheStubLeavesASimulatedTenantAlone()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var tenantId = Guid.CreateVersion7();
        using var client = StubClient(factory, Guid.CreateVersion7(), tenantId, "catalog.product.read");

        Assert.Equal(["catalog.product.read"], await EffectivePermissionsAsync(client, tenantId));
    }

    [Fact]
    public async Task ModulesListsTheEightInOrder()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(factory, ownerId, tenantId);

        var modules = await ModulesAsync(client, tenantId);

        Assert.Equal(tenantId, modules.TenantId);
        // Spec 2026-10-09 §6.2 y spec 2026-10-13 D3: messaging y pipeline van al final y, como pos, no vienen con el signup.
        Assert.Equal(
            ["catalog", "customers", "companies", "quotations", "orders", "reporting", "pos", "messaging", "pipeline", "shopify", "automations", "suppliers", "billing", "developer", "loans", "store", "ai", "copilot", "support", "purchases", "wholesale", "hr", "payroll", "scheduling", "wms", "projects", "coordinadora", "invoicing", "restaurant"],
            modules.Modules.Select(module => module.Key));
        Assert.All(modules.Modules.Where(module => module.Key is not ("pos" or "messaging" or "pipeline" or "automations" or "suppliers" or "billing" or "developer" or "loans" or "store" or "ai" or "copilot" or "support" or "purchases" or "wholesale" or "hr" or "payroll" or "scheduling" or "wms" or "projects" or "coordinadora" or "invoicing" or "restaurant")), module =>
        {
            Assert.True(module.Enabled);
            Assert.True(module.Contracted);
            Assert.Empty(module.MissingDependencies);
        });
        Assert.All(modules.Modules.Where(module => module.Key is "pos" or "messaging" or "pipeline" or "automations" or "suppliers" or "billing" or "developer" or "loans" or "store" or "ai" or "copilot" or "support" or "purchases" or "wholesale" or "hr" or "payroll" or "scheduling" or "wms" or "projects" or "coordinadora" or "invoicing" or "restaurant"), module =>
        {
            Assert.False(module.Enabled);
            Assert.False(module.Contracted);
        });
    }

    [Fact]
    public async Task TurningCustomersOffNamesItAsTheRootCause()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(factory, ownerId, tenantId);

        await DisableAsync(factory, tenantId, TenantModuleKeys.Customers);

        var modules = (await ModulesAsync(client, tenantId)).Modules.ToDictionary(module => module.Key);
        Assert.False(modules["customers"].Contracted);
        Assert.Empty(modules["customers"].MissingDependencies);
        foreach (var key in new[] { "quotations", "orders" })
        {
            Assert.False(modules[key].Enabled);
            Assert.True(modules[key].Contracted);
            Assert.Equal(["customers"], modules[key].MissingDependencies);
        }
    }

    [Fact]
    public async Task ASimulatedTenantSeesEverythingOn()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var tenantId = Guid.CreateVersion7();
        using var client = StubClient(factory, Guid.CreateVersion7(), tenantId);

        var modules = await ModulesAsync(client, tenantId);

        Assert.Equal(28, modules.Modules.Count);
        Assert.All(modules.Modules, module =>
        {
            Assert.True(module.Enabled);
            Assert.True(module.Contracted);
        });
    }

    [Fact]
    public async Task ModulesOfAnotherTenantAreForbidden()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(factory, ownerId, tenantId);

        var response = await client.GetAsync(
            $"/api/v1/tenants/{Guid.CreateVersion7()}/modules", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Sin HTTP: por cookie real, null exige un tenant sin fila con una membresía activa, que no se
    // puede armar por la API.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutARowTheAnswerDependsOnTheScheme(bool isDevelopmentStub)
    {
        var tenantId = Guid.CreateVersion7();

        var response = TenantModulesResponse.From(tenantId, modules: null, isDevelopmentStub, new HashSet<TenantModuleKey>());

        Assert.Equal(TenantModuleKeys.All.Count, response.Modules.Count);
        Assert.All(response.Modules, module =>
        {
            Assert.False(module.HiddenInMenu);
            Assert.Equal(isDevelopmentStub, module.Enabled);
            Assert.Equal(isDevelopmentStub, module.Contracted);
            Assert.Empty(module.MissingDependencies);
        });
    }

    // Spec 2026-12-05: sin HTTP. Esconder la entrada no apaga el módulo: hiddenInMenu viaja aparte de enabled.
    [Fact]
    public void TheHiddenSetOnlyMarksItsKeysAndNeverTurnsAModuleOff()
    {
        var all = TenantModuleSet.FromStored(TenantModuleKeys.All);

        var response = TenantModulesResponse.From(
            Guid.CreateVersion7(), all, isDevelopmentStub: false, new HashSet<TenantModuleKey> { TenantModuleKeys.Catalog });

        Assert.Equal(TenantModuleKeys.All.Select(key => key.Value), response.Modules.Select(module => module.Key));
        Assert.All(response.Modules, module =>
        {
            Assert.Equal(module.Key == "catalog", module.HiddenInMenu);
            Assert.True(module.Enabled);
        });
    }

    private static async Task<ModulesDto> ModulesAsync(HttpClient client, Guid tenantId)
    {
        var response = await client.GetAsync(
            $"/api/v1/tenants/{tenantId}/modules", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var modules = await response.Content.ReadFromJsonAsync<ModulesDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(modules);
        return modules;
    }

    // Spec 2026-11-15 (roles asignables): el signup no concede pos, así que Cajero no concede nada.
    [Fact]
    public async Task TheCatalogMarksTheCashierUnassignableWithoutPos()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(factory, ownerId, tenantId, "advisorship.read");

        var roles = await CatalogRolesAsync(client, tenantId);

        var cashier = roles.Single(role => role.Role == "cashier");
        Assert.False(cashier.Assignable);
        Assert.Empty(cashier.Permissions);
        Assert.True(roles.Single(role => role.Role == "admin").Assignable);
    }

    [Fact]
    public async Task TheCatalogMarksTheCashierAssignableWithPos()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        await EnableAsync(factory, tenantId, TenantModuleKeys.Pos);
        using var client = StubClient(factory, ownerId, tenantId, "advisorship.read");

        var roles = await CatalogRolesAsync(client, tenantId);

        Assert.True(roles.Single(role => role.Role == "cashier").Assignable);
    }

    // Spec 2026-11-16: la pantalla de miembros ofrece lo que trae roles[]; sin los custom no se pueden asignar.
    [Fact]
    public async Task TheCatalogListsTheTenantCustomRoles()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(
            factory, ownerId, tenantId, "advisorship.read", "advisorship.roles.manage", "customers.customer.read");
        await CreateCustomRoleAsync(client, tenantId, "payment-verifier", "Verificador de pagos", "customers.customer.read");
        // Con `pos` apagado nadie puede guardar un permiso de ese módulo por la API (techo de privilegios): el rol ya guardado
        // se siembra directo.
        await SeedCustomRoleAsync(factory, tenantId, "pos-only", "Solo caja", "pos.sale.read");

        var roles = await CatalogRolesAsync(client, tenantId);

        var verifier = roles.Single(role => role.Role == "payment-verifier");
        Assert.Equal("Verificador de pagos", verifier.DisplayName);
        Assert.True(verifier.Assignable);
        Assert.False(roles.Single(role => role.Role == "pos-only").Assignable);
    }

    private static readonly string[] CapabilityPermissions =
    [
        "messaging.conversation.read", "messaging.conversation.manage", "messaging.campaign.manage",
        "messaging.quick_reply.manage", "messaging.resolution_reason.manage", "messaging.business_hours.manage",
        "messaging.team.manage", "messaging.template.manage",
        "pipeline.deal.read", "pipeline.deal.manage", "pipeline.settings.manage",
        "automations.chatbot.read", "automations.chatbot.manage",
        "ai.agent.read", "ai.agent.manage", "ai.copilot.use", "ai.copilot.manage",
    ];

    // Spec 2026-12-08: el signup no prende messaging, pipeline, automations, ai ni copilot.
    [Fact]
    public async Task TheCatalogHidesTheCapabilityPermissionsOfATenantWithoutThem()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(factory, ownerId, tenantId, "advisorship.read");

        var catalog = await CatalogAsync(client, tenantId);

        var offered = catalog.Permissions.Select(permission => permission.Permission).ToArray();
        Assert.DoesNotContain(offered, IsCapabilityPermission);
        Assert.DoesNotContain(catalog.Roles.SelectMany(role => role.Permissions), IsCapabilityPermission);
        Assert.Contains("integrations.connection.read", offered);
        Assert.Contains("integrations.connection.manage", offered);
        Assert.Contains("tenancy.settings.read", offered);
        Assert.True(catalog.Roles.Single(role => role.Role == "advisor").Assignable);
        Assert.True(catalog.Roles.Single(role => role.Role == "admin").Assignable);
    }

    [Fact]
    public async Task TheCatalogOffersTheCapabilityPermissionsOnceTheyAreOn()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        foreach (var key in new[]
        {
            TenantModuleKeys.Messaging, TenantModuleKeys.Pipeline, TenantModuleKeys.Automations,
            TenantModuleKeys.Ai, TenantModuleKeys.Copilot,
        })
        {
            await EnableAsync(factory, tenantId, key);
        }

        using var client = StubClient(factory, ownerId, tenantId, "advisorship.read");

        var catalog = await CatalogAsync(client, tenantId);

        var offered = catalog.Permissions.Select(permission => permission.Permission).ToArray();
        var admin = catalog.Roles.Single(role => role.Role == "admin").Permissions;
        Assert.All(CapabilityPermissions, permission =>
        {
            Assert.Contains(permission, offered);
            Assert.Contains(permission, admin);
        });
    }

    [Fact]
    public async Task TurningAiOffHidesOnlyTheAgentPermissions()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        await EnableAsync(factory, tenantId, TenantModuleKeys.Messaging);
        await EnableAsync(factory, tenantId, TenantModuleKeys.Ai);
        await EnableAsync(factory, tenantId, TenantModuleKeys.Copilot);
        await DisableAsync(factory, tenantId, TenantModuleKeys.Ai);
        using var client = StubClient(factory, ownerId, tenantId, "advisorship.read");

        var catalog = await CatalogAsync(client, tenantId);

        var offered = catalog.Permissions.Select(permission => permission.Permission).ToArray();
        Assert.DoesNotContain("ai.agent.read", offered);
        Assert.DoesNotContain("ai.agent.manage", offered);
        Assert.Contains("ai.copilot.use", offered);
        Assert.Contains("ai.copilot.manage", offered);
        Assert.Contains("messaging.conversation.read", offered);
    }

    private static readonly string[] InboxOnlyRoles = ["inbox-only"];

    // Spec 2026-12-08: lo guardado no se toca; el rol recupera lo suyo si la capacidad vuelve.
    [Fact]
    public async Task ARoleWithOnlyMessagingPermissionsIsSavedButNotOfferedWithoutMessaging()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(
            factory, ownerId, tenantId, "advisorship.read", "advisorship.roles.manage");

        // Como en TheCatalogListsTheTenantCustomRoles: sin `messaging` el permiso no se puede guardar por la API.
        await SeedCustomRoleAsync(factory, tenantId, "inbox-only", "Solo bandeja", "messaging.conversation.read");

        var offered = (await CatalogRolesAsync(client, tenantId)).Single(role => role.Role == "inbox-only");
        Assert.Empty(offered.Permissions);
        Assert.False(offered.Assignable);

        var saved = await client.GetFromJsonAsync<List<SavedRoleDto>>(
            $"/api/v1/tenants/{tenantId}/authorization/roles", TestContext.Current.CancellationToken);
        Assert.NotNull(saved);
        Assert.Equal(
            "messaging.conversation.read", Assert.Single(saved.Single(role => role.Role == "inbox-only").Permissions));

        await EnableAsync(factory, tenantId, TenantModuleKeys.Messaging);

        var recovered = (await CatalogRolesAsync(client, tenantId)).Single(role => role.Role == "inbox-only");
        Assert.True(recovered.Assignable);
        Assert.Equal("messaging.conversation.read", Assert.Single(recovered.Permissions));
    }

    [Fact]
    public async Task InvitingWithAMessagingOnlyRoleWithoutMessagingIsRejected()
    {
        var factory = host.Factory(connectionString => new QepApiFactory(connectionString));
        var (tenantId, ownerId) = await RegisterAsync(factory);
        using var client = StubClient(
            factory, ownerId, tenantId, "advisorship.read", "advisorship.roles.manage", "advisorship.invite");
        await SeedCustomRoleAsync(factory, tenantId, "inbox-only", "Solo bandeja", "messaging.conversation.read");

        var invite = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/memberships",
            new
            {
                email = $"member-{Guid.NewGuid():N}@example.com",
                displayName = "Ana Pérez",
                roles = InboxOnlyRoles,
                advisorCode = (int?)null,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, invite.StatusCode);
        Assert.Contains(
            "tenancy.membership.role_unavailable",
            await invite.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.Ordinal);
    }

    private static bool IsCapabilityPermission(string permission) =>
        permission.StartsWith("messaging.", StringComparison.Ordinal) ||
        permission.StartsWith("pipeline.", StringComparison.Ordinal) ||
        permission.StartsWith("automations.", StringComparison.Ordinal) ||
        permission.StartsWith("ai.", StringComparison.Ordinal);

    private static async Task SeedCustomRoleAsync(
        WebApplicationFactory<Program> factory, Guid tenantId, string key, string displayName, string permission)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IRoleRepository>().Add(Role.Create(
            RoleId.New(), tenantId, key, displayName, string.Empty, [permission], DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<IAuthorizationUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task CreateCustomRoleAsync(
        HttpClient client, Guid tenantId, string key, string displayName, string permission)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/authorization/roles",
            new { key, displayName, description = string.Empty, permissions = new[] { permission } },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<List<CatalogRoleDto>> CatalogRolesAsync(HttpClient client, Guid tenantId) =>
        (await CatalogAsync(client, tenantId)).Roles;

    private static async Task<CatalogDto> CatalogAsync(HttpClient client, Guid tenantId)
    {
        var catalog = await client.GetFromJsonAsync<CatalogDto>(
            $"/api/v1/tenants/{tenantId}/authorization/catalog", TestContext.Current.CancellationToken);
        Assert.NotNull(catalog);
        return catalog;
    }

    private sealed record CatalogDto(List<CatalogRoleDto> Roles, List<CatalogPermissionDto> Permissions);

    private sealed record CatalogPermissionDto(string Permission);

    private sealed record SavedRoleDto(string Role, string[] Permissions);

    private sealed record CatalogRoleDto(string Role, string DisplayName, string[] Permissions, bool Assignable);

    private sealed record ModulesDto(Guid TenantId, List<ModuleDto> Modules);

    private sealed record ModuleDto(string Key, bool Enabled, bool Contracted, string[] MissingDependencies);

    internal static async Task<string[]> EffectivePermissionsAsync(HttpClient client, Guid tenantId)
    {
        var response = await client.GetFromJsonAsync<EffectivePermissionsDto>(
            $"/api/v1/tenants/{tenantId}/authorization/me", TestContext.Current.CancellationToken);
        Assert.NotNull(response);
        return response.Permissions;
    }

    internal static async Task<(Guid TenantId, Guid OwnerUserId)> RegisterAsync(QepApiFactory factory)
    {
        using var bootstrap = StubClient(factory, Guid.CreateVersion7(), Guid.CreateVersion7());
        bootstrap.DefaultRequestHeaders.Add("X-Email", $"owner-{Guid.CreateVersion7():N}@example.com");
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");

        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Modules Test Org",
                slug = $"mod-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var registered = await response.Content.ReadFromJsonAsync<RegisteredDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        return (registered.TenantId, registered.OwnerUserId);
    }

    internal static HttpClient StubClient(
        QepApiFactory factory, Guid subjectId, Guid tenantId, params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId.ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    // Spec 2026-10-08 §3: apagar deja la fila inactiva; contratado = fila activa.
    internal static async Task DisableAsync(QepApiFactory factory, Guid tenantId, TenantModuleKey key)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new TenantId(tenantId);
        var now = DateTimeOffset.UtcNow;
        await dbContext.TenantModules
            .Where(module => module.TenantId == id && module.ModuleKey == key)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(module => module.Status, TenantModuleStatus.Inactive)
                    .SetProperty(module => module.StatusChangedAt, now),
                TestContext.Current.CancellationToken);
    }

    // Contratado = fila activa. Crea la fila si el signup no la dejó (pos no viene con el signup).
    internal static async Task EnableAsync(QepApiFactory factory, Guid tenantId, TenantModuleKey key)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new TenantId(tenantId);
        var now = DateTimeOffset.UtcNow;
        var existing = await dbContext.TenantModules
            .SingleOrDefaultAsync(
                module => module.TenantId == id && module.ModuleKey == key,
                TestContext.Current.CancellationToken);
        if (existing is null)
        {
            dbContext.TenantModules.Add(TenantModule.Create(id, key, "manual", now, null));
        }
        else
        {
            existing.Activate(now);
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    internal static async Task<List<(string Key, string Source)>> RowsAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new TenantId(tenantId);
        var rows = await dbContext.TenantModules
            .AsNoTracking()
            .Where(module => module.TenantId == id)
            .ToListAsync(TestContext.Current.CancellationToken);
        return rows
            .Select(module => (module.ModuleKey.Value, module.Source))
            .OrderBy(row => row.Value, StringComparer.Ordinal)
            .ToList();
    }

    private sealed record RegisteredDto(Guid TenantId, Guid OwnerUserId);

    private sealed record EffectivePermissionsDto(Guid TenantId, string[] Permissions);

    internal sealed class QepApiFactory(
        string connectionString, bool? grantDefaultModulesOnSignup = null, Guid? operatorTenantId = null,
        Action<IServiceCollection>? testServices = null, bool publicPaymentProofLinks = false)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fijados, nunca heredados de appsettings.json ni de los user-secrets de quien corre
            // las pruebas (SDD-CT-17): cualquiera de los dos puede tumbar el arranque.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            // Prendido sólo por la prueba que ejerce la copia pública de los comprobantes de pago: sin bucket público el validador
            // no deja arrancar el host.
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", publicPaymentProofLinks ? "true" : "false");
            if (publicPaymentProofLinks)
            {
                builder.UseSetting("Storage:R2:PublicBucket", "test-public-bucket");
                builder.UseSetting("Storage:R2:PublicBaseUrl", "https://assets.qep.test");
            }

            // Pinned too: Seed:Enabled=true in those user-secrets seeds the development and operator tenants, and the
            // operator console counts them.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("Registration:PublicTenantSignupEnabled", "true");
            builder.UseSetting("Authentication:UseDevelopmentStub", "true");
            if (grantDefaultModulesOnSignup is { } grant)
            {
                builder.UseSetting("Entitlements:GrantDefaultModulesOnSignup", grant ? "true" : "false");
            }

            // Siempre fijado, aunque la prueba no pida operador: un Platform:OperatorTenantId en los
            // user-secrets de quien corre las pruebas convertiría en operador a un tenant ajeno.
            // Vacío vale lo mismo que ausente (OperatorTenantOptionsTests).
            builder.UseSetting("Platform:OperatorTenantId", operatorTenantId?.ToString() ?? string.Empty);
            if (testServices is not null)
            {
                builder.ConfigureTestServices(testServices);
            }
        }
    }
}
