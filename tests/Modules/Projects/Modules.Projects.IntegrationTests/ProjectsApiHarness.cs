using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Projects.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// El arranque compartido de las pruebas de integración del módulo (calco de <c>LoansApiHarness</c>): base ya migrada, un tenant con
/// fila (sin ella no hay máscara de módulos) y un host por prueba. El stub de desarrollo concede sólo los permisos de tenancy: cada
/// cliente pide <c>projects.*</c> por <c>X-Permissions</c>, así cada 403 queda atribuible al permiso o al tenant.
/// </summary>
internal static class ProjectsApiHarness
{
    public const string TenantId = "01900000-0000-7000-8000-000000000001";
    public const string SubjectId = "01900000-0000-7000-8000-000000000002";
    public const string OtherTenantId = "01900000-0000-7000-8000-0000000000ff";
    public const string OtherSubjectId = "01900000-0000-7000-8000-0000000000fe";

    public static string ProjectsUrl(string tenantId = TenantId) =>
        $"/api/v1/tenants/{tenantId}/projects";

    // Desde la imagen ya migrada (spec 2026-11-29): el host de la prueba no vuelve a migrar. La factoría sólo se usa la vez que hay
    // que construir la imagen.
    public static Task<PostgreSqlContainer> StartDatabaseAsync() =>
        MigratedPostgres.StartAsync(
            async connectionString =>
            {
                await using var factory = new QepApiFactory(connectionString);
                _ = factory.Services;
            },
            TestContext.Current.CancellationToken);

    /// <summary>
    /// Siembra la fila del tenant, sus roles de fábrica y sus módulos. Inserta únicamente las claves que faltan, por lo que se puede
    /// llamar dos veces sobre el mismo tenant.
    /// </summary>
    public static async Task SeedTenantAsync(
        QepApiFactory factory,
        string tenantId = TenantId,
        IEnumerable<TenantModuleKey>? modules = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(Guid.Parse(tenantId));
        var now = DateTimeOffset.UtcNow;
        var existing = await tenancy.Tenants.FindAsync([id], TestContext.Current.CancellationToken);
        if (existing is null)
        {
            tenancy.Tenants.Add(Tenant.Create(
                id,
                // El slug es único en la base: un segundo tenant necesita el suyo.
                tenantId == TenantId ? "projects-api-tests" : $"projects-api-{tenantId[^2..]}",
                "Projects API Tests",
                "es-CO",
                "America/Bogota",
                "yyyy-MM-dd",
                MembershipId.New(),
                now));
            await tenancy.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // El tenant se inserta directo y después del arranque, así que nace sin los roles que el alta le sembraría.
        await using var seeding = factory.Services.CreateAsyncScope();
        await seeding.ServiceProvider.GetRequiredService<ITenantRoleSeeder>()
            .SeedAsync(id.Value, TestContext.Current.CancellationToken);

        foreach (var key in modules ?? TenantModuleKeys.All)
        {
            await tenancy.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES ({id.Value}, {key.Value}, {now}, {TenantModuleSources.Seed})
                ON CONFLICT (tenant_id, module_key) DO NOTHING
                """,
                TestContext.Current.CancellationToken);
        }
    }

    /// <summary>La cantidad de filas de <c>audit.entries</c> de una acción sobre un recurso: la auditoría atómica no tiene API de lectura acá.</summary>
    public static async Task<int> CountAuditEntriesAsync(QepApiFactory factory, string action, string resourceId)
    {
        var connectionString = factory.Services
            .GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM audit.entries WHERE action = @action AND resource_id = @resourceId",
            connection);
        count.Parameters.AddWithValue("action", action);
        count.Parameters.AddWithValue("resourceId", resourceId);
        return (int)(long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>La cantidad de filas de <c>audit.entries</c> de una acción, de cualquier recurso: el cronómetro y el registro de tiempo nacen con un
    /// id que la prueba no conoce de antemano.</summary>
    public static async Task<int> CountAuditEntriesByActionAsync(QepApiFactory factory, string action)
    {
        var connectionString = factory.Services
            .GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM audit.entries WHERE action = @action", connection);
        count.Parameters.AddWithValue("action", action);
        return (int)(long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    public static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId,
        params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    public static readonly Guid DesignRole = Guid.Parse("01900000-0000-7000-8000-000000000a02");
    public static readonly Guid SupportRole = Guid.Parse("01900000-0000-7000-8000-000000000a03");

    /// <summary>Deja en Configuración «Desarrollo», «Diseño» y «Soporte» con un COP y un USD distintos por rol (120000 y 35, 80000 y 28): si se confunde
    /// la moneda, la cifra no coincide. «Soporte» sólo tiene pesos. Con <paramref name="developmentInPesos"/> en <c>false</c>, «Desarrollo» queda sólo
    /// con su USD: un proyecto en COP pierde su tarifa.</summary>
    public static async Task PutRolesWithDollarRatesAsync(QepApiFactory factory, bool developmentInPesos = true)
    {
        using var manager = CreateManager(factory);
        var developmentRates = new[] { new { currency = "COP", hourlyRate = 120_000m }, new { currency = "USD", hourlyRate = 35m } }
            .Where(rate => developmentInPesos || rate.currency != "COP")
            .ToArray();
        using var response = await SendAsync(manager, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[]
            {
                new { id = ProjectsQuotationSeed.DevelopmentRole, name = "Desarrollo", archived = false, rates = developmentRates },
                new { id = DesignRole, name = "Diseño", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 80_000m }, new { currency = "USD", hourlyRate = 28m } } },
                new { id = SupportRole, name = "Soporte", archived = false, rates = new[] { new { currency = "COP", hourlyRate = 60_000m } } },
            },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public static HttpClient CreateManager(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage);

    /// <summary>El cliente con <b>sólo</b> <c>projects.billing.manage</c> (tarjeta 631): lo que prueba que el plan de cobro no depende de
    /// <c>projects.read</c> ni de <c>projects.manage</c>.</summary>
    public static HttpClient CreateBillingClient(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, ProjectsPermissions.BillingManage);

    /// <summary>El cliente con <c>projects.read</c> y <c>projects.billing.manage</c>: quien mira las horas con su valor.</summary>
    public static HttpClient CreateBillingReader(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.BillingManage);

    /// <summary>Deja a la persona con el rol «Desarrollo» en el equipo del proyecto (<c>PUT …/team</c>, versión 0).</summary>
    public static async Task PutTeamAsync(QepApiFactory factory, Guid projectId, Guid memberId)
    {
        using var client = CreateBillingReader(factory);
        using var saved = await SendAsync(
            client, HttpMethod.Put, $"{ProjectsUrl()}/{projectId}/team",
            new { members = new[] { new { memberId, roleId = (Guid?)ProjectsQuotationSeed.DevelopmentRole } } }, ifMatch: "\"0\"");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    /// <summary>Un cobro del proyecto en ese estado, sembrado por el agregado y el estado puesto por SQL (esta rama nunca escribe un cobro).</summary>
    public static async Task<Guid> SeedChargeAsync(
        QepApiFactory factory, Guid projectId, long number, Modules.Projects.Domain.ProjectChargeStatus status, string currency = "USD")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var charge = Modules.Projects.Domain.ProjectCharge.Mark(
            Guid.Parse(TenantId), projectId, number, Modules.Projects.Domain.ProjectChargeKind.Milestone, "Anticipo", currency,
            new Modules.Projects.Domain.ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        await ProjectsQuotationSeed.ExecuteSqlAsync(factory, $"UPDATE projects.project_charges SET status = '{status}' WHERE id = '{charge.Id}'");
        return charge.Id;
    }

    /// <summary>Una línea valorada de un borrador, para confirmar un cobro sin pasar por el cálculo (tarjeta 651).</summary>
    public static Modules.Projects.Domain.ChargeDraftLine FrozenLine(Guid storyId, Guid memberId, decimal value) =>
        new(
            new Modules.Projects.Domain.ClaimedHour(
                Guid.CreateVersion7(), storyId, 1, "Talleres", null, memberId, new DateOnly(2026, 12, 18), 90, Guid.CreateVersion7()),
            Guid.CreateVersion7(),
            "Desarrollo",
            95000m,
            Modules.Projects.Domain.ProjectRateSource.Quoted,
            new Modules.Projects.Domain.ChargeServiceType(Guid.CreateVersion7(), "Consultoría", 19),
            19,
            value,
            Late: true,
            Included: true);

    /// <summary>Un cobro por horas ya confirmado por el agregado, con una línea por cada historia y valor (tarjeta 651). Quien llama guarda el
    /// cobro y sus líneas. La empresa tiene que existir: la unidad de trabajo sostiene la referencia al guardar.</summary>
    public static (Modules.Projects.Domain.ProjectCharge Charge, IReadOnlyList<Modules.Projects.Domain.ProjectChargeLine> Lines) ConfirmedCharge(
        Guid tenantId, Guid projectId, long number, Guid memberId, Guid companyId, params (Guid StoryId, decimal Value)[] lines)
    {
        var charge = Modules.Projects.Domain.ProjectCharge.StartDraft(
            tenantId, projectId, number, "Horas trabajadas", "COP", new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 20), null, DateTimeOffset.UtcNow);
        var total = lines.Sum(line => line.Value);
        var frozen = charge.Confirm(
            new Modules.Projects.Domain.ProjectChargeDraft(
                [.. lines.Select(line => FrozenLine(line.StoryId, memberId, line.Value))],
                [],
                [],
                [],
                new Modules.Projects.Domain.ProjectChargeAmounts(total, total, 0m, 0m),
                0m),
            new Modules.Projects.Domain.ProjectChargeIssuer(companyId, "QCode S.A.S.", true),
            advanceChargeId: null,
            DateTimeOffset.UtcNow);
        return (charge, frozen);
    }

    /// <summary>El cobro reclama el registro (<c>charge_id</c>), por SQL.</summary>
    public static async Task ClaimAsync(QepApiFactory factory, Guid entryId, Guid chargeId) =>
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory, $"UPDATE projects.project_time_entries SET charge_id = '{chargeId}' WHERE id = '{entryId}'");

    public static HttpClient CreateReader(QepApiFactory factory) =>
        CreateClient(factory, SubjectId, TenantId, ProjectsPermissions.Read);

    /// <summary>El cliente de un miembro que trabaja el tablero: su <c>UserId</c> es el sujeto (lo exige <c>ProjectsCaller</c>, que atribuye
    /// el cambio a su membresía activa) y pide <c>projects.read</c> y <c>projects.work</c>.</summary>
    public static HttpClient CreateWorkerClient(QepApiFactory factory, ProjectsQuotationSeed.Member member) =>
        CreateClient(factory, member.UserId.ToString(), TenantId, ProjectsPermissions.Read, ProjectsPermissions.Work);

    /// <summary>El cliente de un miembro que gestiona proyectos: su <c>UserId</c> es el sujeto (quien crea una historia necesita membresía
    /// activa) y pide <c>projects.read</c> y <c>projects.manage</c>.</summary>
    public static HttpClient CreateManagerMemberClient(QepApiFactory factory, ProjectsQuotationSeed.Member member) =>
        CreateClient(factory, member.UserId.ToString(), TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage);

    /// <summary>El cliente que además siembra el catálogo (productos y tasas): el stub concede sólo los permisos de tenancy.</summary>
    public static HttpClient CreateCatalogManager(QepApiFactory factory) =>
        CreateClient(
            factory,
            SubjectId,
            TenantId,
            ProjectsPermissions.Read,
            ProjectsPermissions.Manage,
            "catalog.product.read",
            "catalog.product.manage",
            "catalog.tax_rate.manage");

    public sealed record CatalogVariant(Guid Id, string Code, string Name);

    public sealed record CatalogProduct(Guid Id, IReadOnlyList<CatalogVariant> Variants);

    /// <summary>Crea por la API del catálogo una tasa («IVA 19 %») y devuelve su id.</summary>
    public static async Task<Guid> CreateTaxRateAsync(HttpClient client, string tenantId = TenantId)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rates",
            new { name = "IVA 19 %", percentage = 19m },
            TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        return body.GetProperty("id").GetGuid();
    }

    /// <summary>Crea por la API del catálogo un producto de un tipo («Service» o «Physical») con su variante por defecto.</summary>
    public static async Task<CatalogProduct> CreateCatalogProductAsync(
        HttpClient client, string name, string code, string kind, Guid? taxRateId = null, string tenantId = TenantId)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name,
                kind,
                salesUnit = kind == "Service" ? "Hour" : "Unit",
                taxRateId,
                variants = new[]
                {
                    new
                    {
                        code,
                        pricing = new
                        {
                            prices = new Dictionary<string, decimal> { ["COP"] = 100_000m },
                            scales = new[] { new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 } },
                            packagingUnits = Array.Empty<int>(),
                        },
                    },
                },
            },
            TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var product = await response.Content.ReadFromJsonAsync<CatalogProduct>(TestContext.Current.CancellationToken);
        Assert.NotNull(product);
        return product;
    }

    public static async Task DeactivateCatalogProductAsync(HttpClient client, Guid productId, string tenantId = TenantId)
    {
        using var response = await client.PostAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products/{productId}/deactivate", null, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>Un rol «Desarrollo» con el id fijo del seed y una tarifa trampa, y un tipo de servicio real «Desarrollo» sobre un servicio del
    /// catálogo: así el alcance cotizado resuelve nombres y las tarifas tienen dónde filtrarse si algo las copiara.</summary>
    public static async Task<Guid> SeedRoleAndServiceTypeAsync(QepApiFactory factory)
    {
        using var catalog = CreateCatalogManager(factory);
        using var roles = await SendAsync(catalog, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[] { new { id = ProjectsQuotationSeed.DevelopmentRole, name = "Desarrollo", hourlyRate = 120_000m, archived = false } },
        });
        Assert.Equal(System.Net.HttpStatusCode.OK, roles.StatusCode);
        return await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
    }

    /// <summary>Un tipo de servicio real con ese nombre, sobre un servicio nuevo del catálogo, creado por la API, por defecto o no; devuelve su id.</summary>
    public static async Task<Guid> SeedServiceTypeAsync(
        QepApiFactory factory, string name, string productName, string code, bool isDefault = false)
    {
        using var catalog = CreateCatalogManager(factory);
        var service = await CreateCatalogProductAsync(catalog, productName, code, "Service");
        using var type = await SendAsync(
            catalog, HttpMethod.Post, $"{ProjectsUrl()}/service-types",
            new { name, variantId = service.Variants[0].Id, isDefault });
        Assert.Equal(System.Net.HttpStatusCode.Created, type.StatusCode);
        return System.Text.Json.JsonDocument.Parse(await BodyAsync(type)).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Un tipo de servicio de OTRA empresa (<see cref="OtherTenantId"/>), creado por la API con su propio catálogo; devuelve su id. Sirve
    /// para probar que un tipo ajeno es <c>service_type_not_found</c> y no confirma que exista.</summary>
    public static async Task<Guid> SeedForeignServiceTypeAsync(QepApiFactory factory)
    {
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId,
            ProjectsPermissions.Read, ProjectsPermissions.Manage, "catalog.product.read", "catalog.product.manage");
        var product = await CreateCatalogProductAsync(outsider, "Desarrollo ajeno", "SRV-AJE", "Service", tenantId: OtherTenantId);
        using var type = await SendAsync(
            outsider, HttpMethod.Post, $"{ProjectsUrl(OtherTenantId)}/service-types",
            new { name = "Ajeno", variantId = product.Variants[0].Id, isDefault = false });
        Assert.Equal(System.Net.HttpStatusCode.Created, type.StatusCode);
        return System.Text.Json.JsonDocument.Parse(await BodyAsync(type)).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Un cliente por SQL en <c>customers.customers</c> (calco de <c>LoansApiHarness.SeedCustomerAsync</c>): lo mínimo para que
    /// exista, en el tenant dado y activo o no. Proyectos lo lee por su puerto, así que no hace falta pasar por el módulo Clientes.</summary>
    public static async Task<Guid> SeedCustomerAsync(QepApiFactory factory, Guid tenantId, string name, bool active = true)
    {
        var id = Guid.CreateVersion7();
        var connectionString = factory.Services
            .GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO customers.customers (id, tenant_id, name, is_active, completeness, whatsapp_user_id, with_retention, vat_surplus, version, created_at, updated_at)
            VALUES (@id, @tenantId, @name, @active, 'Incomplete', @whatsAppUserId, false, false, 1, now(), now())
            """,
            connection);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("tenantId", tenantId);
        insert.Parameters.AddWithValue("name", name);
        insert.Parameters.AddWithValue("active", active);
        // 'Incomplete' porque CK_customers_complete_fields exige CUC, documento y país a una ficha 'Complete'; único por llamada
        // porque Customers puede exigir un whatsapp_user_id distinto por cliente.
        insert.Parameters.AddWithValue("whatsAppUserId", $"CO.{id:N}");
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Una empresa colombiana por SQL en <c>companies.companies</c>, con una cuenta en cada moneda pedida: lo que el borrador de cobro lee
    /// por su puerto (tarjeta 650). La ciudad es cualquiera del catálogo sembrado, que el CHECK exige en Colombia.</summary>
    public static async Task<Guid> SeedCompanyAsync(
        QepApiFactory factory, Guid tenantId, bool chargesVat = true, bool active = true, string name = "QCode S.A.S.",
        params string[] accountCurrencies)
    {
        var id = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO companies.companies (id, tenant_id, name, tax_id, country, document_type, city_id, charges_vat, is_active, version, created_at, updated_at)
            VALUES ('{id}', '{tenantId}', '{name}', '{id:N}'::text, 'CO', 'NIT', (SELECT id FROM geography.cities LIMIT 1), {chargesVat}, {active}, 1, now(), now())
            """);
        var ordinal = 0;
        foreach (var currency in accountCurrencies)
        {
            await ProjectsQuotationSeed.ExecuteSqlAsync(
                factory,
                $"""
                INSERT INTO companies.company_bank_accounts (company_id, ordinal, bank_name, account_number, currency)
                VALUES ('{id}', {++ordinal}, 'Bancolombia', '100-{currency}', '{currency}')
                """);
        }

        return id;
    }

    /// <summary><c>POST /projects</c> (proyecto en blanco) con el cuerpo dado; devuelve la respuesta para que la prueba afirme el estado.</summary>
    public static Task<HttpResponseMessage> CreateBlankProjectAsync(
        HttpClient client, object body, string? evidenceFile = null, string tenantId = TenantId) =>
        SendAsync(client, HttpMethod.Post, ProjectsUrl(tenantId), body, evidenceFile);

    /// <summary>Un proyecto en blanco insertado por SQL: la siembra de las pruebas de la rebanada 3 (historias de un proyecto en blanco),
    /// que no pasan por <c>POST /projects</c>. Sin épicas ni historias; el responsable es el miembro dado.</summary>
    public static async Task<Guid> InsertBlankProjectAsync(QepApiFactory factory, Guid responsibleMemberId)
    {
        var id = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.projects
                (id, tenant_id, name, status, customer_id, customer_name, quotation_id, quotation_number, responsible_member_id,
                 quoted_scope, version, created_at, updated_at)
            VALUES
                ('{id}', '{TenantId}', 'Proyecto en blanco', 'Active', '{Guid.CreateVersion7()}', 'Verde Esencial S.A.S.', NULL, NULL,
                 '{responsibleMemberId}', NULL, 1, now(), now())
            """);
        return id;
    }

    /// <summary>Abre base, fábrica y tenant sembrado: el arranque que repiten todas las pruebas. <paramref name="configureServices"/>
    /// reemplaza un servicio en el host cuando una prueba necesita un doble; <paramref name="configureHost"/> fija configuración.</summary>
    public static async Task<(PostgreSqlContainer Database, QepApiFactory Factory)> OpenAsync(
        IEnumerable<TenantModuleKey>? modules = null, Action<IServiceCollection>? configureServices = null,
        Action<IWebHostBuilder>? configureHost = null)
    {
        var database = await StartDatabaseAsync();
        var factory = new QepApiFactory(database.GetConnectionString(), configureServices, configureHost);
        await SeedTenantAsync(factory, modules: modules);
        return (database, factory);
    }

    public static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    /// <summary>Toma a mano el candado exclusivo de referencias de un cliente (el que toman el borrado y la fusión) y lo mantiene hasta que
    /// la prueba confirme o suelte la transacción: así las peticiones que lo piden compartido quedan en cola, en un orden que no depende de
    /// cuánto tarde cada una.</summary>
    public static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldExclusiveAsync(
        string connectionString, Guid tenantId, Guid customerId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction);
        command.Parameters.AddWithValue("key", CustomerReferenceLock.KeyFor(tenantId, customerId));
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return (connection, transaction);
    }

    /// <summary>Afirma los estados de una carrera (en orden creciente); si no coinciden, el fallo trae <see cref="DescribeRaceAsync"/>.</summary>
    public static async Task AssertRaceStatusesAsync(
        QepApiFactory factory, HttpStatusCode[] expected, params HttpResponseMessage[] responses)
    {
        if (!responses.Select(response => response.StatusCode).Order().SequenceEqual(expected))
        {
            Assert.Fail($"Expected [{string.Join(", ", expected)}]:{Environment.NewLine}{await DescribeRaceAsync(factory, responses)}");
        }
    }

    /// <summary>Las respuestas de una carrera con sus cuerpos y, de cada 500, la excepción que <c>ApiExceptionHandler</c> dejó en
    /// <c>platform.request_failures</c>: el mensaje de la afirmación explica un 500 sin que haya que reproducirlo (tarjeta 682).</summary>
    public static async Task<string> DescribeRaceAsync(QepApiFactory factory, params HttpResponseMessage[] responses)
    {
        var lines = new List<string>();
        foreach (var response in responses)
        {
            lines.Add($"{(int)response.StatusCode}: {await BodyAsync(response)}");
        }

        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT status_code, error_code, detail FROM platform.request_failures WHERE status_code >= 500 ORDER BY occurred_at", connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            lines.Add($"request_failures {reader.GetInt32(0)} {(reader.IsDBNull(1) ? "-" : reader.GetString(1))}: {reader.GetString(2)}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>El <c>code</c> y el mapa <c>errors</c> (claves en minúscula inicial) de una respuesta de error del backend.</summary>
    public static async Task<(string? Code, Dictionary<string, string[]> Errors)> ProblemOfAsync(HttpResponseMessage response)
    {
        using var document = System.Text.Json.JsonDocument.Parse(await BodyAsync(response));
        var root = document.RootElement;
        var errors = new Dictionary<string, string[]>();
        if (root.TryGetProperty("errors", out var map))
        {
            foreach (var property in map.EnumerateObject())
            {
                errors[property.Name] = property.Value.EnumerateArray().Select(item => item.GetString()!).ToArray();
            }
        }

        return (root.TryGetProperty("code", out var code) ? code.GetString() : null, errors);
    }

    /// <summary>Una extensión del problema (<c>extensions</c> de un ProblemDetails, que viajan en la raíz), por su nombre. Si no viaja, el
    /// elemento es <see cref="System.Text.Json.JsonValueKind.Undefined"/>.</summary>
    public static async Task<System.Text.Json.JsonElement> ProblemExtensionAsync(HttpResponseMessage response, string name)
    {
        using var document = System.Text.Json.JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.TryGetProperty(name, out var value) ? value.Clone() : default;
    }

    /// <summary>Manda la petición y deja el intercambio como evidencia de la tarjeta si se le da <paramref name="evidenceFile"/>.</summary>
    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, object? body = null, string? evidenceFile = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        if (evidenceFile is not null)
        {
            await ApiEvidence.WriteAsync(evidenceFile, request, body, response);
        }

        return response;
    }

    /// <summary>Reloj del tenant movible (calco del de Loans): la prueba fija «ahora» y lo adelanta sin esperar. La zona es Bogotá, UTC−5 y
    /// sin horario de verano. Es el único doble de integración de la rebanada de tiempo.</summary>
    public sealed class MutableTenantClock(DateTimeOffset utcNow) : ITenantClock
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public Task<TenantCalendar> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new TenantCalendar(UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")));

        /// <summary>El <c>configureServices</c> de <see cref="OpenAsync"/> que pone este reloj en lugar del real.</summary>
        public Action<IServiceCollection> Replace() => services =>
        {
            Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.RemoveAll<ITenantClock>(services);
            services.AddSingleton<ITenantClock>(this);
        };
    }

    /// <summary><c>POST …/stories/{key}/timer/start</c>: arranca el cronómetro en la historia.</summary>
    public static string StartTimerUrl(OpenedBoard opened, string key) => $"{opened.StoryUrl(key)}/timer/start";

    /// <summary><c>POST …/timer/stop</c>: detiene el cronómetro de quien llama.</summary>
    public static string StopTimerUrl => $"{ProjectsUrl()}/timer/stop";

    /// <summary><c>POST …/stories/{key}/time-entries</c> con el cuerpo dado: registra tiempo a mano por la ruta real.</summary>
    public static Task<HttpResponseMessage> LogTimeAsync(
        HttpClient client, OpenedBoard opened, string key, object body, string? evidenceFile = null) =>
        SendAsync(client, HttpMethod.Post, $"{opened.StoryUrl(key)}/time-entries", body, evidenceFile);

    public sealed class QepApiFactory(
        string connectionString, Action<IServiceCollection>? configureServices = null, Action<IWebHostBuilder>? configureHost = null)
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
            // Fijado, nunca heredado de appsettings.json: con "infobip" y las claves ausentes el validador de Notifications falla al arrancar.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            // Fijado: los user-secrets del developer pueden traer Seed:Enabled=true y sembrar datos en el tenant de pruebas.
            builder.UseSetting("Seed:Enabled", "false");
            // Spec 2026-12-20 (rebanada 8): ningún worker del host le gana la carrera a la prueba, que llama RunOnceAsync con el instante que quiere.
            builder.UseSetting("Projects:Workers:Enabled", "false");
            // Tarjeta 659: apagada como en producción; la prueba que la necesita la enciende con `configureHost`.
            builder.UseSetting("Projects:PreInvoices:PublicLinks", "false");
            configureHost?.Invoke(builder);

            if (configureServices is not null)
            {
                builder.ConfigureServices(configureServices);
            }
        }
    }
}
