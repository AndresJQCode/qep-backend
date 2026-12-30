using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Catalog.Application;
using Modules.Companies.Application;
using Modules.Customers.Application;
using Modules.Notifications.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Exports;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Storage.Application;
using Modules.Tenancy.Application;
using Npgsql;
using Qep.Testing;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Testcontainers.PostgreSql;

// Las clases comparten un servidor de Postgres (ver StartServerAsync): este tope es el que dimensiona su
// max_connections. Mismo valor que MessagingApiHarness.
[assembly: CollectionBehavior(MaxParallelThreads = Modules.Quotations.IntegrationTests.QuotationsApiHarness.MaxParallelThreads)]

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El arranque compartido de las pruebas de integracion del modulo, mismo criterio que
/// CustomersApiHarness/CatalogApiFactory: una copia por archivo hace que ajustar una deje a las
/// demas probando contra otra configuracion sin que nada avise.
///
/// Dos cosas lo distinguen de Customers/Catalog:
///
/// 1. Sembrar una cotizacion exige datos de **dos** modulos externos (un cliente de Customers con
///    CUC activo, un producto de Catalog con escalas de precio) -- este harness sabe crearlos via
///    sus propios endpoints HTTP, porque los tres modulos viven en el mismo host de
///    <see cref="QepApiFactory"/>.
/// 2. `advisor_id`/`created_by` resuelven una <c>Membership</c> **activa de verdad**
///    (<c>IMembershipDirectory.FindActiveMembershipIdAsync</c>, ver Quotations §1.4) -- a
///    diferencia de Catalog/Customers, que solo auditan el subject crudo del header. El stub de
///    desarrollo autoriza por el header <c>X-Permissions</c> sin tocar la base, asi que un tenant
///    con id fijo y un subject inventado no alcanzan: hace falta una membresia <c>Active</c> real.
///    La unica forma de conseguirla sin la vuelta completa de login de Google es
///    <c>POST /api/v1/auth/register-tenant</c> (mismo mecanismo que usa
///    <c>MembershipLifecycleApiTests</c> en Tenancy), que deja al dueño ya en <c>Active</c>.
/// </summary>
internal static class QuotationsApiHarness
{
    /// <summary>Las pruebas que corren a la vez (<c>CollectionBehavior</c>, arriba) y el cupo del pool.</summary>
    public const int MaxParallelThreads = 16;

    /// <summary>Los hosts propios vivos a la vez (<see cref="OwnHostSlots"/>): cada base propia toma un cupo mientras vive. Con 16
    /// hilos eran hasta 16 arranques simultáneos de un host con todos sus workers, y las pruebas de host propio vencían el
    /// <c>HttpClient</c> de 100 s (suite del 2026-12-28, tarjeta 922). Los pares del pool no lo toman. Ninguna prueba ni fixture
    /// guarda una base propia y pide otra: la que lo haga puede esperar un cupo que no vuelve. El cupo cuenta bases, no hosts: una
    /// prueba que deriva el host con <c>WithWebHostBuilder</c> puede tener dos hosts sobre la misma.</summary>
    public const int OwnHostCapacity = 4;

    /// <summary>Las conexiones de un host propio en el peor caso: 45 a 47 medidas al arrancar (2026-11-30), con un pool de Npgsql
    /// sin un tope menor (los inicializadores de cada módulo corren a la vez y lo dejan lleno hasta que el host se cierra).</summary>
    public const int OwnHostConnections = 48;

    /// <summary>Spec 2026-10-15 §8: la conversión responde el detalle (<see cref="OrderDetailResponse"/>);
    /// las pruebas que sólo necesitan el pedido lo sacan de ahí.</summary>
    public static async Task<OrderResponse?> ReadConvertedOrderAsync(
        this HttpContent content, CancellationToken cancellationToken) =>
        (await content.ReadFromJsonAsync<OrderDetailResponse>(cancellationToken))?.Order;

    /// <summary>
    /// Las sentencias SQL de un solo request, en el orden en que terminaron. El <c>ActivityListener</c> es global al
    /// proceso, las clases de prueba corren en paralelo y en el mismo host hay workers leyendo la base: lo único que
    /// separa el request de todo eso es su traza, que entra por el header <c>traceparent</c> y que comparten todos sus
    /// spans. Filtrar por base o por host contaría también a los workers. Es lo mismo que ve Tempo en producción.
    /// </summary>
    public static async Task<IReadOnlyList<string>> StatementsOfAsync(HttpClient client, HttpRequestMessage request)
    {
        var traceId = ActivityTraceId.CreateRandom();
        var statements = new ConcurrentQueue<string>();

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Npgsql" or "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                options.TraceId == traceId
                    ? ActivitySamplingResult.AllDataAndRecorded
                    : ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == "Npgsql" && activity.TraceId == traceId)
                {
                    statements.Enqueue(activity.GetTagItem("db.query.text")?.ToString() ?? activity.DisplayName);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        request.Headers.Add("traceparent", $"00-{traceId}-{ActivitySpanId.CreateRandom()}-01");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        // Sin esto, una traza que dejara de propagarse daría 0 sentencias y toda comparación pasaría sin medir nada.
        Assert.NotEmpty(statements);

        return statements.ToArray();
    }

    /// <summary>Spec 2026-11-16: mueve la fecha de un pedido abierto con el guardado de «Editar pedido», con las mismas
    /// líneas y la versión que tiene ahora. Devuelve el detalle guardado.</summary>
    public static async Task<OrderDetailResponse> MoveOrderDateAsync(
        HttpClient client, Guid tenantId, Guid orderId, DateOnly orderDate)
    {
        var url = $"/api/v1/tenants/{tenantId}/orders/{orderId}";
        var current = await client.GetFromJsonAsync<OrderDetailResponse>(url, TestContext.Current.CancellationToken);
        Assert.NotNull(current);
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = JsonContent.Create(new SaveOrderEditsRequest(
                [.. current.Items.Select(item => new OrderEditItemRequest(item.VariantId, item.Quantity))],
                null,
                current.Order.Notes,
                current.Order.GlobalScaleFloor,
                current.Order.IsRetail,
                OrderDate: orderDate)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{current.Order.Version}\"");
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.True(
            response.IsSuccessStatusCode,
            $"PUT order date: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        var saved = await response.Content.ReadFromJsonAsync<OrderDetailResponse>(TestContext.Current.CancellationToken);
        Assert.NotNull(saved);
        Assert.Equal(orderDate, saved.Order.OrderDate);
        return saved;
    }

    /// <summary>31 de diciembre de 2026 a las 23:00 en Bogotá, que en UTC ya es 2027: la frontera
    /// de la spec 2026-09-17. Las pruebas del día del tenant fijan acá el reloj del host.</summary>
    public static readonly DateTimeOffset NewYearsEveInBogota = new(2027, 1, 1, 4, 0, 0, TimeSpan.Zero);

    public static string QuotationsUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/quotations";

    /// <summary>Las rutas de Proyectos (spec 2026-12-15): <c>{ProjectsUrl}/quotations</c> y <c>{ProjectsUrl}/roles</c>.</summary>
    public static string ProjectsUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/projects";

    /// <summary>
    /// Una membresía más del tenant, escrita directo (sin invitación), como <c>PipelineApiHarness.SeedMemberAsync</c>: lo que
    /// necesita una cotización de proyecto para tener un estimador distinto del dueño. Con <paramref name="state"/> distinto de
    /// <c>Active</c> sirve para la que no puede ser líder ni estimador.
    /// </summary>
    public static async Task<(Guid MembershipId, Guid UserId)> SeedMemberAsync(
        QepApiFactory factory, Guid tenantId, string? displayName, string state = "Active", string[]? roles = null)
    {
        var membershipId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var name = displayName is null ? "NULL" : $"'{displayName.Replace("'", "''", StringComparison.Ordinal)}'";
        var roleList = string.Join(", ", (roles ?? ["advisor"]).Select(role => $"'{role.Replace("'", "''", StringComparison.Ordinal)}'"));
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO tenancy.memberships (id, user_id, tenant_id, state, roles, origin, invited_at, accepted_at, expires_at, version, created_at, updated_at, display_name)
            VALUES ('{membershipId}', '{userId}', '{tenantId}', '{state}', ARRAY[{roleList}]::text[], 'invitation', now(), now(), now() + interval '3 days', 1, now(), now(), {name})
            """);
        return (membershipId, userId);
    }

    /// <summary>Un rol propio del tenant con esos permisos, guardado directo (spec 2026-12-15 §4): quién puede recibir tareas y tiene
    /// <c>projects.read</c> se calcula con los roles de la base, no con los permisos del stub, así que cada prueba siembra los suyos y
    /// se los da a un miembro con <see cref="SeedMemberAsync"/>.</summary>
    public static async Task SeedCustomRoleAsync(
        QepApiFactory factory, Guid tenantId, string key, string displayName, params string[] permissions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IRoleRepository>().Add(
            Modules.Authorization.Domain.Role.Create(
                Modules.Authorization.Domain.RoleId.New(), tenantId, key, displayName, string.Empty, permissions, DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IAuthorizationUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Una membresía activa que puede ser líder o estimador de una cotización de proyecto (spec 2026-12-19): Proyectos acepta
    /// a quien concede <c>projects.work</c> o <c>projects.manage</c> por sus roles de la base. Asegura una sola vez por tenant el rol
    /// propio <c>project-worker</c> con sólo <c>projects.work</c> y siembra la membresía con él.</summary>
    public static async Task<(Guid MembershipId, Guid UserId)> SeedProjectMemberAsync(
        QepApiFactory factory, Guid tenantId, string? displayName)
    {
        const string roleKey = "project-worker";
        bool exists;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            exists = await scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IRoleRepository>()
                .FindByKeyAsync(tenantId, roleKey, TestContext.Current.CancellationToken) is not null;
        }

        if (!exists)
        {
            await SeedCustomRoleAsync(factory, tenantId, roleKey, "Trabajador de proyectos", Modules.Projects.Application.ProjectsPermissions.Work);
        }

        return await SeedMemberAsync(factory, tenantId, displayName, roles: [roleKey]);
    }

    // Las opciones del DbContext (QuotationsDbContext.ProjectPlanJson): Web y enums por nombre.
    private static readonly JsonSerializerOptions ProjectPlanJson =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    /// Pone el plan de una cotización con plan por SQL, como lo guardaría una rebanada que todavía no existe (los precios los
    /// escribe la 4) o un estado que ninguna ruta de esta rebanada alcanza: el <c>jsonb</c> con la forma camelCase que serializa el
    /// <c>DbContext</c> y los espejos (<c>project_stage</c>, <c>project_name</c>, <c>project_estimator_id</c>) coherentes con él.
    /// </summary>
    public static async Task SeedProjectPlanAsync(QepApiFactory factory, Guid quotationId, ProjectPlan plan)
    {
        var json = JsonSerializer.Serialize(plan, ProjectPlanJson);
        var stage = plan.Stage.ToString();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var updated = await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE quotations.quotations
            SET project_plan = {json}::jsonb, project_stage = {stage}, project_name = {plan.Name},
                project_estimator_id = {plan.EstimatorMemberId}
            WHERE id = {quotationId}
            """,
            TestContext.Current.CancellationToken);
        Assert.Equal(1, updated);
    }

    /// <summary>Guarda la lista de roles del tenant (<c>PUT /projects/roles</c>, con <c>projects.manage</c>): «Desarrollo»
    /// 120000 y «Diseño» 110000, los dos de la evidencia, con los ids que devuelve.</summary>
    public static async Task<(Guid Development, Guid Design)> SaveProjectRolesAsync(HttpClient manager, Guid tenantId)
    {
        var development = Guid.CreateVersion7();
        var design = Guid.CreateVersion7();
        using var response = await manager.PutAsJsonAsync(
            $"{ProjectsUrl(tenantId)}/roles",
            new
            {
                roles = new[]
                {
                    new { id = development, name = "Desarrollo", hourlyRate = 120_000m, archived = false },
                    new { id = design, name = "Diseño", hourlyRate = 110_000m, archived = false },
                },
            },
            TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (development, design);
    }

    /// <summary>Un servicio del catálogo (producto de tipo <c>Service</c> con su única variante, que lleva el id del producto) con la tasa
    /// de IVA dada; sin tasa, exento. Devuelve el id de la variante.</summary>
    public static async Task<Guid> CreateServiceVariantAsync(HttpClient client, Guid tenantId, string name, Guid? taxRateId = null)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name,
                kind = "Service",
                salesUnit = "Hour",
                taxRateId,
                variants = new[]
                {
                    new
                    {
                        code = $"SRV-{Guid.NewGuid():N}"[..12],
                        pricing = new
                        {
                            prices = new Dictionary<string, decimal> { ["COP"] = 100_000m },
                            scales = DefaultScales(100_000m),
                            packagingUnits = Array.Empty<int>(),
                        },
                    },
                },
            },
            TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var body = await response.Content.ReadFromJsonAsync<ProductResponseDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    /// <summary>Un tipo de servicio de la configuración de Proyectos (<c>POST /projects/service-types</c>) sobre una variante de servicio
    /// del catálogo; devuelve su id.</summary>
    public static async Task<Guid> SaveProjectServiceTypeAsync(
        HttpClient manager, Guid tenantId, string name, Guid variantId, bool isDefault)
    {
        var response = await manager.PostAsJsonAsync(
            $"{ProjectsUrl(tenantId)}/service-types",
            new { name, variantId, isDefault },
            TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>El caso del prototipo de precio (spec 2026-12-15 de precio, §6): roles «Desarrollo» y «Diseño» en la configuración,
    /// los tipos «Desarrollo» (servicio exento, el de por defecto) e «Implantación» (servicio al 19 %) y las siete filas del alcance
    /// con sus ids. Con <see cref="ScopeBody"/> y <see cref="PricingBody"/> arma lo que las rutas esperan; los montos son los de la
    /// tarjeta: total 68.000.000, gravado 7.000.000, exento 61.000.000, IVA 1.330.000, con opcional 77.500.000.</summary>
    public sealed class ProjectPrototype
    {
        public Guid Development { get; init; }

        public Guid Design { get; init; }

        /// <summary>La tasa de IVA del catálogo de «Implantación» (19 %): las pruebas la cambian después de guardar el precio.</summary>
        public Guid TaxRateId { get; init; }

        public Guid DevelopmentType { get; init; }

        public Guid ImplantationType { get; init; }

        public Guid DevelopmentVariant { get; init; }

        public Guid ImplantationVariant { get; init; }

        public Guid Discovery { get; } = Guid.CreateVersion7();

        public Guid Build { get; } = Guid.CreateVersion7();

        public Guid Testing { get; } = Guid.CreateVersion7();

        public Guid GoLive { get; } = Guid.CreateVersion7();

        public Guid Mobile { get; } = Guid.CreateVersion7();

        public Guid Workshops { get; } = Guid.CreateVersion7();

        public Guid Survey { get; } = Guid.CreateVersion7();

        public Guid Modules { get; } = Guid.CreateVersion7();

        public Guid TestPlan { get; } = Guid.CreateVersion7();

        public Guid Training { get; } = Guid.CreateVersion7();

        public Guid InitialSupport { get; } = Guid.CreateVersion7();

        public Guid App { get; } = Guid.CreateVersion7();

        /// <summary>Roles, servicios y tipos de la configuración del tenant.</summary>
        public static async Task<ProjectPrototype> SaveAsync(HttpClient manager, Guid tenantId)
        {
            var (development, design) = await SaveProjectRolesAsync(manager, tenantId);
            var vat = await CreateTaxRateAsync(manager, tenantId, "IVA 19 %", 19);
            var developmentVariant = await CreateServiceVariantAsync(manager, tenantId, "Desarrollo a la medida");
            var implantationVariant = await CreateServiceVariantAsync(manager, tenantId, "Implantación del portal", vat);
            return new ProjectPrototype
            {
                Development = development,
                Design = design,
                TaxRateId = vat,
                DevelopmentVariant = developmentVariant,
                ImplantationVariant = implantationVariant,
                DevelopmentType = await SaveProjectServiceTypeAsync(manager, tenantId, "Desarrollo", developmentVariant, isDefault: true),
                ImplantationType = await SaveProjectServiceTypeAsync(manager, tenantId, "Implantación", implantationVariant, isDefault: false),
            };
        }

        /// <summary>El alcance que arma el estimador: sólo texto y horas (las de «Desarrollo» suman 300). Con
        /// <paramref name="withoutDiscovery"/> sin la fase «Descubrimiento»: el alcance que queda tras quitarla al devolver a
        /// estimación.</summary>
        public object ScopeBody(bool withoutDiscovery = false) => new
        {
            phases = new[]
            {
                withoutDiscovery
                    ? null
                    : Phase(Discovery, "Descubrimiento", false, Item(Workshops, "Talleres", 20m), Item(Survey, "Levantamiento", 40m)),
                Phase(Build, "Construcción", false, Item(Modules, "Módulos", 100m)),
                Phase(Testing, "Pruebas", false, Item(TestPlan, "Plan de pruebas", 60m)),
                Phase(GoLive, "Salida a producción", false, Item(Training, "Capacitación", 10m), Item(InitialSupport, "Soporte inicial", 20m)),
                Phase(Mobile, "App móvil", true, Item(App, "App", 50m)),
            }.OfType<object>().ToArray(),
            items = Array.Empty<object>(),
            assumptions = "El cliente entrega los textos.",
            exclusions = "Sin hosting.",
        };

        /// <summary>El cuerpo del precio del prototipo: 12.000.000 + 31.000.000 + 16.000.000 + 9.000.000 y la opcional de 9.500.000;
        /// los valores de la fase 1 y la 4 escritos (gravado y exento) y los de «Construcción», «Pruebas» y la opcional por repartir.</summary>
        public object PricingBody(
            object[]? milestones = null,
            object? billingAccount = null,
            string? validUntil = null,
            string currency = "COP",
            decimal developmentRate = 120_000m,
            ProjectBillingModeBody billing = ProjectBillingModeBody.Fixed,
            object? support = null) => new
            {
                pricingMode = "PerPhase",
                globalPrice = (decimal?)null,
                defaultServiceTypeId = DevelopmentType,
                billingMode = billing.ToString(),
                rates = new object[]
                {
                    new { roleId = Development, hourlyRate = developmentRate },
                },
                phases = new object[]
                {
                    new { id = Discovery, optional = false, price = 12_000_000m },
                    new { id = Build, optional = false, price = 31_000_000m },
                    new { id = Testing, optional = false, price = 16_000_000m },
                    new { id = GoLive, optional = false, price = 9_000_000m },
                    new { id = Mobile, optional = true, price = 9_500_000m },
                },
                items = new object[]
                {
                    new { id = Workshops, serviceTypeId = (Guid?)ImplantationType, value = (decimal?)4_000_000m },
                    new { id = Survey, serviceTypeId = (Guid?)null, value = (decimal?)8_000_000m },
                    new { id = Modules, serviceTypeId = (Guid?)null, value = (decimal?)null },
                    new { id = TestPlan, serviceTypeId = (Guid?)null, value = (decimal?)null },
                    new { id = Training, serviceTypeId = (Guid?)ImplantationType, value = (decimal?)3_000_000m },
                    new { id = InitialSupport, serviceTypeId = (Guid?)null, value = (decimal?)6_000_000m },
                    new { id = App, serviceTypeId = (Guid?)null, value = (decimal?)null },
                },
                support = support ?? new { days = 0, price = (decimal?)null, serviceTypeId = (Guid?)null },
                milestones = milestones ?? [],
                billingAccount,
                validUntil,
                pricesCurrency = currency,
            };

        /// <summary>El precio global del prototipo: 77.500.000 por todo el alcance, con la «App móvil» como una fase más (ninguna es
        /// opcional ni trae precio) y los valores de todos los ítems escritos, con la suma del precio.</summary>
        public object GlobalPricingBody(object[]? milestones = null) => new
        {
            pricingMode = "Global",
            globalPrice = (decimal?)77_500_000m,
            defaultServiceTypeId = DevelopmentType,
            billingMode = ProjectBillingModeBody.Fixed.ToString(),
            rates = new object[]
            {
                new { roleId = Development, hourlyRate = 120_000m },
            },
            phases = new object[]
            {
                new { id = Discovery, optional = false, price = (decimal?)null },
                new { id = Build, optional = false, price = (decimal?)null },
                new { id = Testing, optional = false, price = (decimal?)null },
                new { id = GoLive, optional = false, price = (decimal?)null },
                new { id = Mobile, optional = false, price = (decimal?)null },
            },
            items = new object[]
            {
                new { id = Workshops, serviceTypeId = (Guid?)ImplantationType, value = (decimal?)4_000_000m },
                new { id = Survey, serviceTypeId = (Guid?)null, value = (decimal?)8_000_000m },
                new { id = Modules, serviceTypeId = (Guid?)null, value = (decimal?)31_000_000m },
                new { id = TestPlan, serviceTypeId = (Guid?)null, value = (decimal?)16_000_000m },
                new { id = Training, serviceTypeId = (Guid?)ImplantationType, value = (decimal?)3_000_000m },
                new { id = InitialSupport, serviceTypeId = (Guid?)null, value = (decimal?)6_000_000m },
                new { id = App, serviceTypeId = (Guid?)null, value = (decimal?)9_500_000m },
            },
            support = new { days = 0, price = (decimal?)null, serviceTypeId = (Guid?)null },
            milestones = milestones ?? [],
            billingAccount = (object?)null,
            validUntil = (string?)null,
            pricesCurrency = "COP",
        };

        /// <summary>Los tres hitos de la tarjeta: 40 % al aprobar, 30 % al entregar «Construcción» y 30 % al cierre.</summary>
        public object[] FortyThirtyThirty() =>
        [
            Milestone("Al aprobar", "Approval", null, "Percent", 40m),
            Milestone("Al entregar construcción", "PhaseDelivery", Build, "Percent", 30m),
            Milestone("Al cierre", "Closing", null, "Percent", 30m),
        ];

        public static object Milestone(string name, string trigger, Guid? phaseId, string unit, decimal amount) =>
            new { id = Guid.CreateVersion7(), name, trigger, phaseId, date = (string?)null, unit, amount };

        private static object Phase(Guid id, string name, bool optional, params object[] items) =>
            new { id, name, optional, items };

        private object Item(Guid id, string text, decimal hours) => new
        {
            id,
            text,
            detail = $"{text}: entregable acordado con el cliente",
            estimates = new object[] { new { roleId = Development, hours } },
        };
    }

    public enum ProjectBillingModeBody
    {
        Fixed,
        Executed,
    }

    /// <summary>
    /// Spec 2026-10-08 §3: apaga un módulo dejando su fila en <c>inactive</c>, como el SQL de respaldo
    /// del README. Ya no se borra: contratado = fila activa, y la fila inactiva es la que se reactiva.
    /// </summary>
    public static async Task DisableModuleAsync(
        QepApiFactory factory, Guid tenantId, Modules.Tenancy.Domain.TenantModuleKey key)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider
            .GetRequiredService<Modules.Tenancy.Infrastructure.Persistence.TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(tenantId);
        var now = DateTimeOffset.UtcNow;
        await dbContext.TenantModules
            .Where(module => module.TenantId == id && module.ModuleKey == key)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(module => module.Status, Modules.Tenancy.Domain.TenantModuleStatus.Inactive)
                    .SetProperty(module => module.StatusChangedAt, now),
                TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Lo prende otra vez: reactiva la fila si existe (inactiva) o la crea con origen <c>manual</c>, el
    /// que escribe el SQL de «Operación». Crearla siempre chocaría con la PK de la fila inactiva.
    /// </summary>
    public static async Task EnableModuleAsync(
        QepApiFactory factory, Guid tenantId, Modules.Tenancy.Domain.TenantModuleKey key)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider
            .GetRequiredService<Modules.Tenancy.Infrastructure.Persistence.TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(tenantId);
        var now = DateTimeOffset.UtcNow;
        var row = await dbContext.TenantModules
            .SingleOrDefaultAsync(
                module => module.TenantId == id && module.ModuleKey == key,
                TestContext.Current.CancellationToken);
        if (row is null)
        {
            dbContext.TenantModules.Add(Modules.Tenancy.Domain.TenantModule.Create(id, key, "manual", now, note: null));
        }
        else if (row.Status != Modules.Tenancy.Domain.TenantModuleStatus.Active)
        {
            row.Activate(now);
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>El huso con el que nacen los tenants de este harness (ver
    /// <see cref="RegisterTenantAsync"/>).</summary>
    public static readonly TimeZoneInfo BogotaTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    /// <summary>Cómo escribe un Excel un instante para un tenant de Bogotá (spec 2026-09-17, punto
    /// 8a): la hora local al minuto y sin offset. Los tenants de este harness nacen en
    /// America/Bogota.</summary>
    public static string LocalMinuteInBogota(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, BogotaTimeZone)
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// El "hoy" del tenant, que desde la spec 2026-09-17 es quien decide qué venció y qué entra en
    /// un rango. Derivarlo de <c>DateTime.UtcNow</c> no es lo mismo: Bogotá es UTC-5, así que entre
    /// las 19:00 locales y la medianoche la fecha UTC ya es la de mañana, y ahí el "ayer" de UTC es
    /// el hoy del tenant. Una prueba que arma su vigencia así pasa de día y falla de noche.
    /// </summary>
    public static DateOnly TodayInBogota() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, BogotaTimeZone).DateTime);

    /// <summary>El rango de alta que pide el export de cotizaciones: la última semana y mañana, en la fecha del tenant.</summary>
    public static string CurrentCreatedRange()
    {
        var today = TodayInBogota();
        return $"createdFrom={Iso(today.AddDays(-7))}&createdTo={Iso(today.AddDays(1))}";
    }

    /// <summary>El rango de conversión que pide el export de pedidos: la última semana y mañana, en la fecha del tenant.</summary>
    public static string CurrentConvertedRange()
    {
        var today = TodayInBogota();
        return $"convertedFrom={Iso(today.AddDays(-7))}&convertedTo={Iso(today.AddDays(1))}";
    }

    public static string Iso(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Un pedido convertido hoy, sin comprobantes (pago pendiente), con <see cref="ConvertToOrderAsync"/>. Con <paramref name="isStorePickup"/> la cotización
    /// nace de recogida en tienda (spec 2026-10-05). Con <paramref name="withRetention"/> el cliente tiene una
    /// Retefuente del 2,5 % asignada (spec impuestos por tipo §7.4), que la cotización congela y el pedido hereda.</summary>
    public static async Task<OrderResponse> CreateOrderAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId, string? identificationNumber = null,
        Guid? taxRateId = null, bool isStorePickup = false, bool withRetention = false)
    {
        IReadOnlyList<Guid>? rates = withRetention
            ? [await InsertWithholdingRateAsync(factory, tenantId, "Retefuente 2,5 %", "Retefuente", 2.5m)]
            : null;
        var customerId = await CreateActiveCustomerAsync(
            client, tenantId, identificationNumber, withholdingTaxRateIds: rates);
        var productId = await CreateProductWithScalesAsync(client, tenantId, taxRateId: taxRateId);
        var quotation = await CreateSentQuotationAsync(
            client, factory, tenantId, customerId, productId,
            parties: isStorePickup ? new QuotationPartiesRequest(null, null, IsStorePickup: true) : null);
        return await ConvertToOrderAsync(client, tenantId, quotation.Id);
    }

    /// <summary>Convierte una cotización enviada en pedido, sin comprobantes: el pago queda pendiente, que es el único caso en el
    /// que la conversión no los exige.</summary>
    public static async Task<OrderResponse> ConvertToOrderAsync(HttpClient client, Guid tenantId, Guid quotationId)
    {
        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotationId}/order",
            new ConvertQuotationToOrderRequest(null, []),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var order = await response.Content.ReadConvertedOrderAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(order);
        return order;
    }

    private const string TemplateDatabase = "qep_template_quotations";

    // La espera es larga a propósito: un cupo vuelve cuando termina una prueba de host propio (segundos o un par de minutos), y
    // vencerla sólo dice que alguien no dispuso su base.
    private static readonly OwnHostSlots OwnHosts = new(OwnHostCapacity, TimeSpan.FromMinutes(15));

    // Un solo contenedor por ensamblado, con una plantilla ya migrada: cada prueba clona la plantilla
    // (CREATE DATABASE … TEMPLATE) y su host sólo comprueba que no hay migraciones pendientes. Copia de
    // AutomationsApiHarness/MessagingApiHarness: no hay un proyecto de pruebas compartido donde ponerlo.
    // El servidor arrancado, o la falla que no es pasajera, una vez por ensamblado (SharedServerStart, tests/Shared): un
    // transitorio de Docker se reintenta y una plantilla rota hace fallar al instante a todas las pruebas, no de a una.
    private static readonly SharedServerStart<PostgreSqlContainer> SharedServer = new(StartServerAsync);

    // Postgres rechaza dos CREATE DATABASE simultáneos desde la misma plantilla: los clones van de a uno.
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    /// <summary>Una base limpia y migrada para esta prueba, para un host propio: toma un cupo de <see cref="OwnHostCapacity"/> hasta
    /// que se borra en <c>DisposeAsync</c>.</summary>
    public static async Task<TestDatabase> StartDatabaseAsync()
    {
        var slot = await OwnHosts.AcquireAsync(TestContext.Current.CancellationToken);
        try
        {
            var database = await CloneAsync();
            database.Slot = slot;
            return database;
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }

    /// <summary>La base de un par del pool (<see cref="QuotationsTestPool"/>): sin cupo, porque su host no corre workers y el pool ya
    /// acota cuántos hay.</summary>
    internal static Task<TestDatabase> StartPooledDatabaseAsync() => CloneAsync();

    private static async Task<TestDatabase> CloneAsync()
    {
        var server = await SharedServerAsync();
        var name = $"t_{Guid.CreateVersion7():N}";
        await CloneGate.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            await ExecuteAdminAsync(server, $"CREATE DATABASE \"{name}\" TEMPLATE \"{TemplateDatabase}\"");
        }
        finally
        {
            CloneGate.Release();
        }

        return new TestDatabase(server, name);
    }

    /// <summary>Un par base + host prestado del pool (<see cref="QuotationsTestPool"/>): la forma normal de una prueba que corre
    /// con la configuración por defecto. El host no corre <c>IHostedService</c>; una prueba que espera el efecto de un worker, que
    /// cambia la configuración del host o que deja DDL sigue con <see cref="StartDatabaseAsync"/> y su propio
    /// <see cref="QepApiFactory"/>.</summary>
    public static Task<PooledLease> RentAsync() => QuotationsTestPool.RentAsync();

    /// <summary>Una base vacía, sin migrar, en el mismo servidor. Para las pruebas de migración, que suben
    /// desde cero hasta una migración puntual (y bajan): un clon de la plantilla ya trae todo. Toma un cupo de
    /// <see cref="OwnHostCapacity"/> como una base propia.</summary>
    public static async Task<TestDatabase> StartEmptyDatabaseAsync()
    {
        var slot = await OwnHosts.AcquireAsync(TestContext.Current.CancellationToken);
        try
        {
            var server = await SharedServerAsync();
            var name = $"e_{Guid.CreateVersion7():N}";
            await ExecuteAdminAsync(server, $"CREATE DATABASE \"{name}\"");
            return new TestDatabase(server, name) { Slot = slot };
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }

    private static Task<PostgreSqlContainer> SharedServerAsync() => SharedServer.GetAsync();

    private static async Task<PostgreSqlContainer> StartServerAsync()
    {
        var server = await DockerTransientRetry.RunAsync(StartServerContainerAsync);
        try
        {
            await CreateTemplateAsync(server);
        }
        catch
        {
            // La plantilla falló con el contenedor ya arriba: sin esto quedaría vivo y el siguiente intento levantaría otro.
            await DisposeQuietlyAsync(server);
            throw;
        }

        return server;
    }

    // Un intento: un contenedor que no llega a estar listo se dispone antes de lanzar, para que el reintento no deje otro vivo.
    private static async Task<PostgreSqlContainer> StartServerContainerAsync()
    {
        // Sin el token de una prueba: el servidor es de todas, y cancelar la primera no puede dejar a las
        // demás sin base.
        var server = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            // Las clases corren en paralelo (MaxParallelThreads, arriba), cada prueba con su host y sus pools
            // de Npgsql por módulo, más los workers: el límite por defecto (100) se agota con 53300. Mismo
            // margen que MessagingApiHarness. fsync, synchronous_commit y full_page_writes apagados: la base
            // es desechable y lo que se mide es la lógica, no la durabilidad.
            .WithCommand(
                "-c", "max_connections=900",
                "-c", "fsync=off",
                "-c", "synchronous_commit=off",
                "-c", "full_page_writes=off")
            .Build();
        try
        {
            await server.StartWithCleanPoolAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            TestContext.Current.SendDiagnosticMessage(
                $"quotations-harness: the shared Postgres did not start ({exception.GetType().Name}: {exception.Message})");
            await DisposeQuietlyAsync(server);
            throw;
        }

        return server;
    }

    private static async Task DisposeQuietlyAsync(PostgreSqlContainer server)
    {
        try
        {
            await server.DisposeAsync();
        }
#pragma warning disable CA1031 // El contenedor ya falló: la excepción que importa es la del arranque, no la de su cierre.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TestContext.Current.SendDiagnosticMessage(
                $"quotations-harness: could not dispose a failed Postgres container ({exception.GetType().Name})");
        }
    }

    private static async Task CreateTemplateAsync(PostgreSqlContainer server)
    {
        await ExecuteAdminAsync(server, $"CREATE DATABASE \"{TemplateDatabase}\"");

        // El host migra al arrancar: arrancarlo una vez contra la plantilla la deja con todo.
        using (var factory = new QepApiFactory(ConnectionStringFor(server, TemplateDatabase)))
        using (factory.CreateClient())
        {
        }

        // Una conexión viva a la plantilla haría fallar todos los clones.
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync(server, $"ALTER DATABASE \"{TemplateDatabase}\" WITH ALLOW_CONNECTIONS false");
    }

    private static string ConnectionStringFor(PostgreSqlContainer server, string database) =>
        new NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = database }.ConnectionString;

    private static async Task ExecuteAdminAsync(PostgreSqlContainer server, string sql)
    {
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>La base de una prueba en el servidor compartido.</summary>
    public sealed class TestDatabase(PostgreSqlContainer server, string name) : IAsyncDisposable
    {
        /// <summary>El cupo de host propio que tomó la base (<see cref="OwnHostSlots"/>); se suelta al borrarla.</summary>
        internal IDisposable? Slot { get; set; }

        public string GetConnectionString() => ConnectionStringFor(server, name);

        public async ValueTask DisposeAsync()
        {
            try
            {
                NpgsqlConnection.ClearPool(new NpgsqlConnection(GetConnectionString()));
                await ExecuteAdminAsync(server, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            }
            finally
            {
                Slot?.Dispose();
            }
        }
    }

    // Sin que la fábrica lo guarde (CreateUntrackedClient): un host del pool vive todo el ensamblado y su lista de clientes sólo
    // crecería. Mismas opciones que factory.CreateClient(); el cliente lo dispone la prueba.
    public static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId,
        params string[] permissions)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    /// <summary>Los permisos que necesita un cliente para sembrar (cliente, producto) y ejercer
    /// el modulo bajo prueba de punta a punta.</summary>
    public static readonly string[] ManagerPermissions =
    [
        QuotationsPermissions.QuotationRead,
        QuotationsPermissions.QuotationManage,
        OrdersPermissions.OrderRead,
        OrdersPermissions.OrderManage,
        CustomersPermissions.CustomerRead,
        CustomersPermissions.CustomerManage,
        CustomersPermissions.ClassificationRead,
        CustomersPermissions.ClassificationManage,
        CatalogPermissions.ProductRead,
        CatalogPermissions.ProductManage,
        CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage,
        StoragePermissions.FileUpload,
        StoragePermissions.FileRead,
        // Desde que `Quotation.EnsureComplete` exige cuenta de cobro para enviar, armar una
        // cotización enviable pasa por la API de Companies.
        CompaniesPermissions.CompanyRead,
        CompaniesPermissions.CompanyManage
    ];

    /// <summary>Lo de <see cref="ManagerPermissions"/> más aprobar pedidos. Aparte porque aprobar
    /// tiene permiso propio: quien registra el pedido (gestión) no es quien lo revisa, y una prueba
    /// que sólo convierte no tiene por qué poder aprobar.</summary>
    public static readonly string[] ApproverPermissions =
        [.. ManagerPermissions, OrdersPermissions.OrderApprove];

    /// <summary>Quien gestiona cotizaciones de proyecto: lo de <see cref="ManagerPermissions"/> más <c>projects.read</c> y
    /// <c>projects.manage</c>. El stub concede sólo lo que dice <c>X-Permissions</c>: cada prueba pide los suyos.</summary>
    public static readonly string[] ProjectManagerPermissions =
        [.. ManagerPermissions, QuotationsPermissions.ProjectRead, QuotationsPermissions.ProjectManage];

    /// <summary>Quien sólo lee (el estimador, otro compañero): <c>projects.read</c> y leer cotizaciones, sin <c>projects.manage</c>.</summary>
    public static readonly string[] ProjectReaderPermissions =
        [QuotationsPermissions.ProjectRead, QuotationsPermissions.QuotationRead];

    /// <summary>Registra un tenant nuevo (signup publico) para conseguir una Membership de dueño
    /// ya en estado Active, y devuelve un cliente autenticado como ese dueño con los permisos
    /// pedidos.</summary>
    public static Task<(Guid TenantId, Guid OwnerUserId, HttpClient Client)> RegisterTenantAsync(
        QepApiFactory factory, params string[] permissions) =>
        RegisterTenantInTimeZoneAsync(factory, "America/Bogota", permissions);

    /// <summary>Lo mismo que <see cref="RegisterTenantAsync"/> con otro huso: el barrido de
    /// vencimiento corta el día por tenant (spec 2026-09-17, punto 1).</summary>
    public static async Task<(Guid TenantId, Guid OwnerUserId, HttpClient Client)> RegisterTenantInTimeZoneAsync(
        QepApiFactory factory, string timeZone, params string[] permissions)
    {
        var email = $"owner-{Guid.CreateVersion7():N}@example.com";
        using var bootstrap = CreateClient(
            factory, Guid.CreateVersion7().ToString(), Guid.CreateVersion7().ToString());
        bootstrap.DefaultRequestHeaders.Add("X-Email", email);
        bootstrap.DefaultRequestHeaders.Add("X-Email-Verified", "true");

        var response = await bootstrap.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new
            {
                displayName = "Quotations Test Org",
                slug = $"org-{Guid.NewGuid():N}"[..12],
                defaultCulture = "es-CO",
                timeZone,
                dateFormat = "yyyy-MM-dd",
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var registered = await response.Content.ReadFromJsonAsync<RegisterTenantResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        // El alta deja los ajustes del tenant recién nacido (compra mínima de 1 unidad, decisión del owner 2026-11-23). Estas
        // pruebas parten de un tenant sin fila, con el por defecto de Quotations (6 unidades o 500.000 COP / 200 USD); el
        // alta con sus ajustes la cubre QuotationsNewTenantProvisioningTests.
        await ExecuteSqlAsync(
            factory,
            $"DELETE FROM quotations.tenant_quotation_settings WHERE tenant_id = '{registered.TenantId}'");

        var client = CreateClient(
            factory, registered.OwnerUserId.ToString(), registered.TenantId.ToString(), permissions);
        return (registered.TenantId, registered.OwnerUserId, client);
    }

    public static async Task<Guid> EnsureCityIdAsync(HttpClient client)
    {
        var departments = await client.GetFromJsonAsync<List<GeographyDepartmentDto>>(
            "/api/v1/departments", TestContext.Current.CancellationToken);
        Assert.NotNull(departments);
        Assert.NotEmpty(departments);

        foreach (var department in departments)
        {
            var cities = await client.GetFromJsonAsync<List<GeographyCityDto>>(
                $"/api/v1/cities?departmentId={department.Id}",
                TestContext.Current.CancellationToken);
            if (cities is { Count: > 0 })
            {
                return cities[0].Id;
            }
        }

        throw new InvalidOperationException(
            "No seeded DIVIPOLA department has at least one city.");
    }

    public sealed record CityInDepartment(Guid CityId, Guid DepartmentId);

    /// <summary>Dos ciudades de departamentos distintos, en el orden en que la API devuelve los
    /// departamentos: la primera es la misma que <see cref="EnsureCityIdAsync"/>, asi que un
    /// cliente creado con <see cref="CreateActiveCustomerAsync"/> vive en <c>First</c>.</summary>
    public static async Task<(CityInDepartment First, CityInDepartment Second)> EnsureCityIdsInTwoDepartmentsAsync(
        HttpClient client)
    {
        var departments = await client.GetFromJsonAsync<List<GeographyDepartmentDto>>(
            "/api/v1/departments", TestContext.Current.CancellationToken);
        Assert.NotNull(departments);

        var found = new List<CityInDepartment>();
        foreach (var department in departments)
        {
            if (found.Count == 2)
            {
                break;
            }

            var cities = await client.GetFromJsonAsync<List<GeographyCityDto>>(
                $"/api/v1/cities?departmentId={department.Id}",
                TestContext.Current.CancellationToken);
            if (cities is { Count: > 0 })
            {
                found.Add(new CityInDepartment(cities[0].Id, department.Id));
            }
        }

        if (found.Count < 2)
        {
            throw new InvalidOperationException(
                "Fewer than two seeded DIVIPOLA departments have at least one city.");
        }

        return (found[0], found[1]);
    }

    /// <summary>Agrega una direccion de envio a la libreta del cliente y la marca principal
    /// (<c>POST /customers/{id}/addresses</c>). Devuelve el id de la fila nueva. Es la operacion
    /// que antes del spec 2026-09-18 movia el domicilio del cliente.</summary>
    public static async Task<Guid> AddPrincipalAddressAsync(
        HttpClient client,
        Guid tenantId,
        Guid customerId,
        Guid cityId,
        string address = "Carrera 7 # 71-21")
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers/{customerId}/addresses",
            new { name = "Oficina", address, cityId, isPrincipal = true },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return Assert.Single(customer.Addresses, item => item.IsPrincipal).Id;
    }

    // name/prefix quedan en null por defecto y se generan unicos por llamada: nombre y prefijo
    // de clasificacion son unicos por tenant, y varias pruebas (p. ej. filtros del listado)
    // necesitan mas de un cliente -- y por lo tanto mas de una clasificacion -- en el mismo
    // tenant.
    public static async Task<Guid> CreateClassificationAsync(
        HttpClient client, Guid tenantId, string? name = null, string? prefix = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers/classifications",
            new { name = name ?? $"Mediano-{suffix}", prefix = prefix ?? $"C{suffix}" },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<ClassificationResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    /// <summary>Un pedido mayorista sin aprobar, por el puerto que usa la orden de compra vinculada. Sin
    /// <paramref name="clientId"/> crea el cliente.</summary>
    public static async Task<(Guid OrderId, Guid ProductId)> CreateWholesaleOrderAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId, Guid ownerUserId, Guid? clientId = null)
    {
        var customerId = clientId ?? await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        await using var scope = factory.Services.CreateAsyncScope();
        var advisorId = await AdvisorMembershipIdAsync(scope.ServiceProvider, tenantId, ownerUserId);
        var result = await scope.ServiceProvider.GetRequiredService<IWholesaleOrderGateway>().CreateAsync(
            new WholesaleOrderDraft(
                tenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), "OC-0001", customerId, advisorId, billing.CompanyId,
                billing.Currency, null, [new WholesaleOrderLine(Guid.CreateVersion7(), productId, 1m, 90_000m)]),
            TestContext.Current.CancellationToken);
        return (result.OrderId, productId);
    }

    public static async Task<Guid> AdvisorMembershipIdAsync(IServiceProvider services, Guid tenantId, Guid userId)
    {
        var advisorId = await services.GetRequiredService<IMembershipDirectory>()
            .FindActiveMembershipIdAsync(userId, tenantId, TestContext.Current.CancellationToken);
        Assert.NotNull(advisorId);
        return advisorId.Value;
    }

    /// <summary>Da de alta un cliente con CUC activo y devuelve su id -- la referencia blanda que
    /// consume <c>IQuotationCustomerLookup</c>. La identificacion es unica por tenant, asi que
    /// tambien se genera distinta en cada llamada por defecto.</summary>
    public static async Task<Guid> CreateActiveCustomerAsync(
        HttpClient client,
        Guid tenantId,
        string? identificationNumber = null,
        bool withRetention = false,
        bool vatSurplus = false,
        string? personType = null,
        bool withDocument = true,
        IReadOnlyList<Guid>? withholdingTaxRateIds = null,
        string name = "Verde Esencial S.A.S.",
        string? phone = "310 935 2187",
        string? businessName = null)
    {
        var cityId = await EnsureCityIdAsync(client);
        var classificationId = await CreateClassificationAsync(client, tenantId);

        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers",
            new
            {
                name,
                businessName,
                identificationType = withDocument ? "NIT" : null,
                identificationNumber = !withDocument ? null : identificationNumber
                    ?? $"900.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-1",
                phone,
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                // Desde ff107a7 el pais es obligatorio en el alta y en el PUT, que reemplaza el
                // recurso entero. CO porque el cityId de arriba es DIVIPOLA, que solo describe
                // Colombia: con otro pais la regla pediria cityName y no cityId.
                country = "CO",
                // Spec 2026-10-26: la ficha del cliente trae el tipo de persona; null es «sin clasificar».
                personType,
                cityId,
                classificationId,
                // Se ignora desde impuestos por tipo (spec §9.2): la retención son las tasas de abajo.
                withRetention,
                vatSurplus,
                withholdingTaxRateIds = withholdingTaxRateIds ?? []
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<CustomerResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    /// <summary>El id de Madrid (código 28) en el catálogo de regiones de España que siembra Geography: la región que las
    /// pruebas de provincia guardada mandan como <c>regionId</c>.</summary>
    public static async Task<Guid> MadridRegionIdAsync(HttpClient client)
    {
        var regions = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/countries/ES/regions", TestContext.Current.CancellationToken);
        return regions.EnumerateArray()
            .Single(region => region.GetProperty("code").GetString() == "28")
            .GetProperty("id").GetGuid();
    }

    /// <summary>Un id de departamento colombiano tal como lo devuelve <c>GET /countries/CO/regions</c>: el que el frontend
    /// puede conservar al cambiar de país.</summary>
    public static async Task<Guid> ColombianDepartmentRegionIdAsync(HttpClient client)
    {
        var regions = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/countries/CO/regions", TestContext.Current.CancellationToken);
        return regions.EnumerateArray().First().GetProperty("id").GetGuid();
    }

    /// <summary>Un cliente de España con su provincia, creado por <c>POST /customers</c> como lo haría la pantalla: país, ciudad
    /// escrita y <c>regionId</c>. Es el que lee el cliente embebido de la cotización.</summary>
    public static async Task<Guid> CreateForeignCustomerWithRegionAsync(
        HttpClient client, Guid tenantId, Guid regionId)
    {
        var classificationId = await CreateClassificationAsync(client, tenantId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers",
            new
            {
                name = "Verde Esencial S.L.",
                identificationType = "NIF",
                identificationNumber = $"B-{Random.Shared.Next(10000000, 99999999)}",
                phone = "+34 910 000 000",
                email = "compras@verde.es",
                address = "Calle Gran Via 28",
                country = "ES",
                cityName = "Madrid",
                regionId,
                classificationId,
                vatSurplus = false
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<CustomerResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    /// <summary>El alta exige teléfono (<c>CustomerWriteRules</c>): un contacto sin teléfono sólo existe por datos que no pasaron
    /// por el alta, así que la prueba le borra el teléfono por SQL.</summary>
    public static async Task ClearCustomerPhoneAsync(string connectionString, Guid customerId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE customers.customers SET phone = NULL, phone_e164 = NULL WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", customerId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>Spec 2026-11-10 §4.1: <c>contactId</c> pasa a ser contacto de <c>companyId</c>
    /// (<c>PUT /customers/{id}/company</c>). Sin ligar, un cliente es una empresa o una persona suelta.</summary>
    public static async Task LinkContactAsync(HttpClient client, Guid tenantId, Guid contactId, Guid companyId)
    {
        var response = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/customers/{contactId}/company",
            new { companyId },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Cambia el excedente de IVA y, si se pasan, las tasas de retención de un cliente ya creado -- para probar
    /// que una cotización ya creada **no** se entera mientras no corra el consumidor de Quotations (spec 901), y los
    /// hosts que la usan no lo corren; las que ya no son borrador nunca se enteran (spec impuestos por tipo D17, D24). El resto de
    /// los campos se repiten tal cual porque <c>UpdateCustomerRequest</c> reemplaza el recurso entero; tasas en null las
    /// conserva.</summary>
    public static async Task UpdateCustomerRetentionAsync(
        HttpClient client,
        Guid tenantId,
        Guid customerId,
        string identificationNumber,
        bool withRetention,
        bool vatSurplus,
        string? personType = null,
        IReadOnlyList<Guid>? withholdingTaxRateIds = null)
    {
        var cityId = await EnsureCityIdAsync(client);
        var classificationId = await CreateClassificationAsync(client, tenantId);

        // El PUT del cliente exige el If-Match de su versión vigente (tarjeta gXTzsqKn): se lee la ficha justo antes.
        var customerUrl = $"/api/v1/tenants/{tenantId}/customers/{customerId}";
        var current = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(customerUrl, TestContext.Current.CancellationToken);
        var update = new HttpRequestMessage(HttpMethod.Put, customerUrl)
        {
            Content = JsonContent.Create(
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber,
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                // Desde ff107a7 el pais es obligatorio en el alta y en el PUT, que reemplaza el
                // recurso entero. CO porque el cityId de arriba es DIVIPOLA, que solo describe
                // Colombia: con otro pais la regla pediria cityName y no cityId.
                country = "CO",
                // En un PUT, ausente borra el tipo de persona (spec 2026-10-26): se repite el que haya.
                personType,
                cityId,
                classificationId,
                withRetention,
                vatSurplus,
                withholdingTaxRateIds
            }),
        };
        update.Headers.TryAddWithoutValidation("If-Match", $"\"{current.GetProperty("version").GetInt64()}\"");
        using var response = await client.SendAsync(update, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Una tasa de retención en el catálogo del tenant, por SQL: crearla por la API exige una empresa del país y, con
    /// base mínima, una UVT cargada, y esa cadena es de las pruebas de Catalog (mismo criterio que
    /// <c>TaxRateCustomerFixtures</c>). La base mínima va en UVT.
    /// </summary>
    public static async Task<Guid> InsertWithholdingRateAsync(
        QepApiFactory factory,
        Guid tenantId,
        string name,
        string type,
        decimal percentage,
        decimal? minimumBase = null,
        string country = "CO",
        Guid? cityId = null,
        string appliesTo = "All")
    {
        var id = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.tax_rates
                (id, tenant_id, name, percentage, type, country, minimum_base, city_id, is_active, version, created_at, updated_at,
                 applies_to)
            VALUES ({id}, {tenantId}, {name}, {percentage}, {type}, {country}, {minimumBase}, {cityId}, true, 1, now(), now(),
                    {appliesTo})
            """,
            TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Asigna una tasa municipal a la empresa (spec ReteICA por empresa §7.3), por SQL como
    /// <see cref="InsertWithholdingRateAsync"/>: la validación del alta es de las pruebas de Companies.</summary>
    public static async Task AssignCompanyWithholdingRateAsync(
        QepApiFactory factory, Guid tenantId, Guid companyId, Guid taxRateId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO companies.company_withholding_tax_rates (company_id, tax_rate_id, tenant_id)
            VALUES ({companyId}, {taxRateId}, {tenantId})
            """,
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Deja al tenant sin tasa de IVA del envío. Desde el spec 2026-11-17 §5.3, crear una empresa colombiana con IVA por la
    /// API (<see cref="CreateCompanyWithBankAccountAsync"/>, <see cref="CreateSentQuotationAsync"/>) fija la de 19 %: la
    /// prueba que necesita el tenant sin ella la borra después de crear la empresa. Por SQL, para no pedir el permiso de
    /// ajustes del tenant.
    /// </summary>
    public static async Task ClearFreightTaxRateAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE quotations.tenant_quotation_settings SET freight_tax_rate_id = NULL WHERE tenant_id = {tenantId}",
            TestContext.Current.CancellationToken);
    }

    /// <summary>Una sentencia SQL suelta contra la base del host (para simular un documento anterior a una migración).
    /// Devuelve las filas afectadas.</summary>
    public static async Task<int> ExecuteSqlAsync(QepApiFactory factory, string sql)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.Database.ExecuteSqlRawAsync(sql, TestContext.Current.CancellationToken);
    }

    /// <summary>Registra al cliente como agente retenedor de ReteICA en el municipio (spec §7.4), por SQL; con
    /// <paramref name="remove"/> lo quita.</summary>
    public static async Task SetWithholdingAgentAsync(
        QepApiFactory factory, Guid tenantId, Guid customerId, Guid cityId, bool remove = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        if (remove)
        {
            await dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM customers.customer_withholding_agent_cities
                WHERE customer_id = {customerId} AND type = 'ReteICA' AND city_id = {cityId}
                """,
                TestContext.Current.CancellationToken);
            return;
        }

        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO customers.customer_withholding_agent_cities (customer_id, country, type, city_id, tenant_id)
            VALUES ({customerId}, 'CO', 'ReteICA', {cityId}, {tenantId})
            """,
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Cambia una tasa del catálogo después de elegida, por SQL como lo haría su pantalla: el porcentaje y si está activa
    /// (<c>null</c> deja lo actual). Para verificar que la foto congelada de un documento no se mueve.
    /// </summary>
    public static async Task ChangeTaxRateAsync(
        QepApiFactory factory, Guid taxRateId, decimal? percentage = null, bool? isActive = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE catalog.tax_rates
            SET percentage = COALESCE({percentage}, percentage),
                is_active = COALESCE({isActive}, is_active),
                version = version + 1,
                updated_at = now()
            WHERE id = {taxRateId}
            """,
            TestContext.Current.CancellationToken);
    }

    /// <summary>Le asigna otra tasa a un producto que ya está en documentos, por SQL como lo haría su pantalla.</summary>
    public static async Task AssignProductTaxRateAsync(QepApiFactory factory, Guid productId, Guid taxRateId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE catalog.products
            SET tax_rate_id = {taxRateId},
                version = version + 1,
                updated_at = now()
            WHERE id = {productId}
            """,
            TestContext.Current.CancellationToken);
    }

    /// <summary>El valor de la unidad tributaria de un año (spec impuestos por tipo §7.3), por SQL: cargarlo por la API
    /// es de la consola del operador.</summary>
    public static async Task InsertTaxUnitValueAsync(QepApiFactory factory, string country, int year, decimal value)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.tax_unit_values (country, year, value, updated_at, updated_by)
            VALUES ({country}, {year}, {value}, now(), {Guid.CreateVersion7()})
            """,
            TestContext.Current.CancellationToken);
    }

    public static async Task DeactivateCustomerAsync(HttpClient client, Guid tenantId, Guid customerId)
    {
        var response = await client.PostAsync(
            $"/api/v1/tenants/{tenantId}/customers/{customerId}/deactivate",
            content: null,
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Da de alta un producto activo con precio base en COP y, salvo que se pidan escalas
    /// propias, las tres del ejemplo del propio documento (1-9 sin descuento, 10-19 5%, 20+ 10%).
    /// <paramref name="taxRateId"/> es opcional -- un producto sin tasa de impuesto asignada
    /// cotiza con 0% (RN-013). <paramref name="packagingUnits"/> son los empaques del producto:
    /// desde el 2026-10-01 una escala "packaging_unit" no trae numero propio y usa estos, asi que
    /// toda escala de empaque necesita que se pasen.
    ///
    /// Sin opciones, así que su única variante lleva el id del producto (Catalog, <c>Product.Create</c>):
    /// el id que devuelve sirve tal cual como <c>variantId</c> en las líneas (spec 2026-10-20 §4).
    /// </summary>
    public static async Task<Guid> CreateProductWithScalesAsync(
        HttpClient client,
        Guid tenantId,
        decimal baseCop = 100_000m,
        object[]? scales = null,
        Guid? taxRateId = null,
        int[]? packagingUnits = null,
        IReadOnlyDictionary<string, decimal>? prices = null)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            // Variantes (Catalog, Tarea 5): un producto sin opciones lleva su código y su precio en
            // su única variante.
            new
            {
                name = "Vela de soja",
                taxRateId,
                variants = new[]
                {
                    new
                    {
                        code = $"VS-{Guid.NewGuid():N}"[..12],
                        pricing = new
                        {
                            // A given map wins over the COP shorthand, so tests can price in any currency.
                            prices = prices ?? new Dictionary<string, decimal> { ["COP"] = baseCop },
                            scales = scales ?? DefaultScales(baseCop),
                            packagingUnits = packagingUnits ?? []
                        }
                    }
                }
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<ProductResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    /// <summary>Da de alta una tasa de impuesto de Catalog, para probar el impuesto por línea
    /// (RN-013) sin depender de otro archivo de pruebas.</summary>
    public static async Task<Guid> CreateTaxRateAsync(
        HttpClient client, Guid tenantId, string name, int percentage)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/tax-rates",
            new { name, percentage },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<TaxRateResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    /// <summary>
    /// Le cambia código y nombre a un producto de <see cref="CreateProductWithScalesAsync"/> por la
    /// API de Catalog, con el mismo precio y las mismas escalas: el PUT reemplaza el recurso
    /// entero, y así lo único que cambia es lo que la prueba quiere ver cambiar.
    /// </summary>
    public static async Task RenameProductAsync(
        HttpClient client, Guid tenantId, Guid productId, string name, string code,
        decimal baseCop = 100_000m)
    {
        // El PUT de Catalog pide la versión leída y la variante por su id (Tarea 5).
        var current = await client.GetFromJsonAsync<ProductResponseDto>(
            $"/api/v1/tenants/{tenantId}/catalog/products/{productId}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(current);
        var response = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products/{productId}",
            new
            {
                expectedVersion = current.Version,
                name,
                variants = new[]
                {
                    new
                    {
                        id = Assert.Single(current.Variants).Id,
                        code,
                        pricing = new { prices = new Dictionary<string, decimal> { ["COP"] = baseCop }, scales = DefaultScales(baseCop) }
                    }
                }
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static object[] DefaultScales(decimal baseCop) =>
    [
        new
        {
            fromUnit = 1, toUnit = 9, discount = 0m,
            restriction = "multiple", multiple = 1
        },
        new
        {
            fromUnit = 10, toUnit = 19, discount = 5m,
            restriction = "multiple", multiple = 1
        },
        new
        {
            fromUnit = 20, toUnit = 999_999, discount = 10m,
            restriction = "multiple", multiple = 1
        }
    ];

    /// <summary>Un producto cuyas escalas dejan un hueco a proposito (sólo cubren 10-19), para
    /// probar la decision confirmada de "cantidad fuera de cualquier escala -> 0%".</summary>
    public static Task<Guid> CreateProductWithGapInScalesAsync(
        HttpClient client, Guid tenantId, decimal baseCop = 100_000m) =>
        CreateProductWithScalesAsync(
            client,
            tenantId,
            baseCop,
            [
                new
                {
                    fromUnit = 10, toUnit = 19, discount = 5m,
                    restriction = "multiple", multiple = 1
                }
            ]);

    private static readonly string[] Sizes = ["M", "L"];

    public sealed record Shirt(Guid ProductId, Guid M, Guid L, Guid OptionId, Guid ValueM, Guid ValueL);

    public sealed record OptionValueDto(Guid Id, string Name);

    public sealed record OptionDto(Guid Id, IReadOnlyList<OptionValueDto> Values);

    public sealed record VariantDto(Guid Id, string Code, string Name);

    public sealed record ProductDto(Guid Id, long Version, IReadOnlyList<VariantDto> Variants);

    public static object[] NoDiscountScales() =>
    [
        new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 }
    ];

    public static object Pricing(decimal cop, object[] scales) => new
    {
        prices = new Dictionary<string, decimal> { ["COP"] = cop },
        scales,
        packagingUnits = Array.Empty<int>()
    };

    /// <summary>Un producto con la opción «Talla» M y L: CAM-M a 30.000 y CAM-L a 32.000 COP, con las
    /// mismas escalas salvo que <paramref name="scalesL"/> le dé a L las suyas. El nombre visible de cada
    /// variante es «{<paramref name="name"/>} – M» y «{<paramref name="name"/>} – L».</summary>
    public static async Task<Shirt> CreateShirtInTwoSizesAsync(
        HttpClient client, Guid tenantId, object[]? scales = null, object[]? scalesL = null, string name = "Camiseta")
    {
        scales ??= NoDiscountScales();
        scalesL ??= scales;
        var optionResponse = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/options",
            new { name = "Talla", values = Sizes },
            TestContext.Current.CancellationToken);
        Assert.True(optionResponse.IsSuccessStatusCode, await optionResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var option = await optionResponse.Content.ReadFromJsonAsync<OptionDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(option);
        var valueM = option.Values.Single(value => value.Name == "M").Id;
        var valueL = option.Values.Single(value => value.Name == "L").Id;

        var productResponse = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            new
            {
                name,
                optionIds = new[] { option.Id },
                variants = new object[]
                {
                    new { code = "CAM-M", optionValueIds = new[] { valueM }, pricing = Pricing(30_000m, scales) },
                    new { code = "CAM-L", optionValueIds = new[] { valueL }, pricing = Pricing(32_000m, scalesL) },
                }
            },
            TestContext.Current.CancellationToken);
        Assert.True(productResponse.IsSuccessStatusCode, await productResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var product = await productResponse.Content.ReadFromJsonAsync<ProductDto>(TestContext.Current.CancellationToken);
        Assert.NotNull(product);

        return new Shirt(
            product.Id,
            product.Variants.Single(variant => variant.Code == "CAM-M").Id,
            product.Variants.Single(variant => variant.Code == "CAM-L").Id,
            option.Id,
            valueM,
            valueL);
    }

    /// <summary>
    /// Sube un archivo real a Storage (misma sesión de carga firmada que ya usa el resto del
    /// backend) y lo deja en <c>Available</c>. Devuelve su id. Necesita
    /// <see cref="QepApiFactory.ObjectStorage"/> del mismo <paramref name="factory"/> que sirvió
    /// <paramref name="client"/>.
    /// </summary>
    public static async Task<Guid> CreateAvailableFileAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId,
        string mimeType, byte[] payload, string fileName, string ownerType = "User")
    {
        var sessionResponse = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/files",
            new
            {
                ownerId = Guid.NewGuid(),
                ownerType,
                name = fileName,
                mimeType,
                sizeBytes = payload.Length,
            },
            TestContext.Current.CancellationToken);
        sessionResponse.EnsureSuccessStatusCode();
        var session = await sessionResponse.Content.ReadFromJsonAsync<UploadSessionResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(session);

        // Simula que R2 acepta los bytes por la URL prefirmada -- mismo mecanismo que
        // StorageFlowTests en el propio módulo Storage.
        factory.ObjectStorage.Upload(session.StorageKey, payload);

        var completeResponse = await client.PostAsync(
            $"/api/v1/tenants/{tenantId}/files/{session.FileResourceId}/complete",
            content: null,
            TestContext.Current.CancellationToken);
        completeResponse.EnsureSuccessStatusCode();

        return session.FileResourceId;
    }

    /// <summary>US-12: un PDF disponible, del tamaño mínimo con firma binaria válida -- lo que
    /// <c>SendQuotationRequest.PdfFileId</c> espera.</summary>
    public static Task<Guid> CreateAvailablePdfFileAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId) =>
        CreateAvailableFileAsync(
            client, factory, tenantId, "application/pdf", "%PDF-1.7\nquotation"u8.ToArray(), "quotation.pdf");

    /// <summary>US-14: un comprobante de pago disponible. PDF y no JPG/PNG a propósito -- los
    /// tres tipos son válidos para <c>OrderPaymentProofResolver</c>, pero construir un JPG/PNG
    /// minúsculo que además pase la verificación de firma binaria real de Storage es frágil; un
    /// PDF mínimo válido ya lo tiene <see cref="CreateAvailablePdfFileAsync"/>.</summary>
    public static Task<Guid> CreateAvailablePaymentProofFileAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId) =>
        CreateAvailableFileAsync(
            client, factory, tenantId, "application/pdf", "%PDF-1.7\nproof"u8.ToArray(), "proof.pdf");

    /// <summary>Spec 2026-09-16: un comprobante v2 (<c>PaymentProof</c>) de imagen. Storage lo deja
    /// en WebP y en staging/ al completarlo (D7, D8), y lo mueve al público cuando se adjunta (D9).
    /// </summary>
    public static async Task<Guid> CreateAvailablePaymentProofImageAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        using var image = new Image<Rgba32>(64, 48, Color.CornflowerBlue);
        await using var png = new MemoryStream();
        await image.SaveAsPngAsync(png, TestContext.Current.CancellationToken);
        return await CreateAvailableFileAsync(
            client, factory, tenantId, "image/png", png.ToArray(), "comprobante.png", ownerType: "PaymentProof");
    }

    /// <summary>Crea una cotización, le agrega un ítem y la marca como enviada -- el punto de
    /// partida que necesita toda prueba de conversión a pedido (US-13 exige <c>Sent</c>).</summary>
    /// <summary>
    /// Una empresa con una cuenta bancaria, que es de donde la cotización copia su cuenta de
    /// cobro: <c>QuotationBillingAccountRequest</c> la valida contra las cuentas de la empresa
    /// antes de copiarla, así que no alcanza con inventar un nombre de banco. Colombiana (<c>CO</c>/<c>NIT</c>, con ciudad del
    /// catálogo) salvo que se pida otro <paramref name="country"/> y <paramref name="documentType"/> (spec 2026-12-12: una
    /// empresa <c>ES</c>/<c>NIF</c> con ciudad por nombre, como en <c>CreateSpanishCompanyAsync</c> de las vecinas).
    /// </summary>
    public static async Task<(Guid CompanyId, string BankName, string AccountNumber, string Currency)>
        CreateCompanyWithBankAccountAsync(
            HttpClient client,
            Guid tenantId,
            string currency = "COP",
            Guid? cityId = null,
            string country = "CO",
            string documentType = "NIT")
    {
        const string bankName = "Bancolombia";
        var accountNumber = $"{Random.Shared.Next(100000000, 999999999)}";
        var taxId = country == "CO"
            ? $"901.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-2"
            : $"B{Random.Shared.Next(10000000, 99999999)}";

        var companyId = await CreateCompanyAsync(
            client, tenantId, "QEP Comercial S.A.S.", taxId, "facturacion@qep.example.co",
            [new { bankName, accountNumber, currency }], cityId, country, documentType);
        return (companyId, bankName, accountNumber, currency);
    }

    /// <summary>El alta de una empresa por HTTP, con lo que cambia entre pruebas. Devuelve su id.</summary>
    public static async Task<Guid> CreateCompanyAsync(
        HttpClient client,
        Guid tenantId,
        string name,
        string taxId,
        string email,
        object[] bankAccounts,
        Guid? cityId = null,
        string country = "CO",
        string documentType = "NIT")
    {
        var isColombian = country == "CO";
        if (isColombian)
        {
            cityId ??= await EnsureCityIdAsync(client);
        }

        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/companies",
            new
            {
                name,
                bankAccounts,
                taxId,
                country,
                documentType,
                cityId = isColombian ? cityId : null,
                cityName = isColombian ? null : "Madrid",
                phone = "6015550000",
                email,
                address = "Carrera 7 # 71-21",
            },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<CompanyResponseDto>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body.Id;
    }

    /// <param name="variantId">La variante de la única línea (spec 2026-10-20 §4). Para un producto sin
    /// opciones —todo lo que crea <see cref="CreateProductWithScalesAsync"/>— es el id del producto: su
    /// variante por defecto nace con ese id.</param>
    public static async Task<QuotationResponse> CreateSentQuotationAsync(
        HttpClient client,
        QepApiFactory factory,
        Guid tenantId,
        Guid clientId,
        Guid variantId,
        string? paymentMethod = "Transferencia",
        QuotationPartiesRequest? parties = null,
        string? notes = null)
    {
        // Los tres datos que `Quotation.EnsureComplete` exige para enviar (f656ec9): productos,
        // vigencia y cuenta de cobro. La vigencia la pone `CreateQuotationAsync`; las otras dos,
        // acá. Sin la cuenta el envío devuelve 422 `quotation.billing.account_required`, y el
        // error aparece en la aserción de la prueba que llamó a este helper, no acá.
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var quotation = await CreateQuotationAsync(
            client,
            tenantId,
            clientId,
            validUntil: null,
            billingAccount: new QuotationBillingAccountRequest(
                billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
            // Ya no es un requisito para convertir en pedido (2026-09-12: el editor dejó de
            // pedirla, así que exigirla bloqueaba toda cotización nueva). El parámetro se queda
            // por si alguna prueba puntual quiere una cotización con forma de pago cargada.
            paymentMethod: paymentMethod,
            // Null es el caso normal: factura y entrega a los datos del cliente. Una prueba que
            // necesita recogida en tienda (spec 2026-10-05) la pide acá.
            parties: parties,
            notes: notes);
        await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/items",
            new AddQuotationItemRequest(variantId, 1m),
            TestContext.Current.CancellationToken);
        var pdfFileId = await CreateAvailablePdfFileAsync(client, factory, tenantId);
        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/send",
            new SendQuotationRequest(pdfFileId),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var sent = await response.Content.ReadFromJsonAsync<QuotationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(sent);
        return sent;
    }

    /// <summary>Una cotización con empresa facturadora, que desde impuestos por tipo (spec §7.7) es lo que el envío
    /// exige además de la vigencia (<c>quotation.billing.account_required</c>). Para las pruebas que envían una
    /// cotización sin productos.</summary>
    public static async Task<QuotationResponse> CreateSendableQuotationAsync(
        HttpClient client, Guid tenantId, Guid clientId, DateOnly? validUntil = null)
    {
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        return await CreateQuotationAsync(
            client, tenantId, clientId, validUntil,
            new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency));
    }

    /// <summary>Nace con vigencia porque <c>Quotation.Send</c> la exige: sin
    /// <c>ValidUntil</c> la cotización nunca vencería y quedaría convertible a pedido para
    /// siempre. Las pruebas que necesitan otra fecha (el barrido de vencimiento) la pasan acá
    /// mismo por el parámetro <c>validUntil</c>, en vez de sobrescribirla después con
    /// <c>PUT /quotations/{quotationId}</c>, que sigue disponible en <c>Sent</c>.</summary>
    public static async Task<QuotationResponse> CreateQuotationAsync(
        HttpClient client,
        Guid tenantId,
        Guid clientId,
        DateOnly? validUntil = null,
        QuotationBillingAccountRequest? billingAccount = null,
        string? paymentMethod = null,
        QuotationPartiesRequest? parties = null,
        string? notes = null)
    {
        var response = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId),
            new CreateQuotationRequest(
                clientId,
                validUntil ?? TodayInBogota().AddDays(30),
                paymentMethod,
                notes,
                parties,
                billingAccount),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<QuotationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        return body;
    }

    /// <summary>Reemplaza los procesadores de exportación por los de la prueba. Los reales se
    /// sacan primero: dos del mismo kind hacen explotar al runner al construirse.</summary>
    public static WebApplicationFactory<Program> WithExportProcessors(
        this WebApplicationFactory<Program> factory, params IExportJobProcessor[] processors) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IExportJobProcessor>();
            foreach (var processor in processors)
            {
                services.AddSingleton(processor);
            }
        }));

    public static async Task<Guid> EnqueueExportJobAsync(
        WebApplicationFactory<Program> factory,
        Guid tenantId,
        Guid requestedBy,
        ExportJobKind kind = ExportJobKind.Quotations,
        string filters = "{}")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var job = ExportJob.Enqueue(
            Guid.CreateVersion7(), tenantId, requestedBy, kind, filters, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IExportJobQueue>().Add(job);
        await scope.ServiceProvider.GetRequiredService<IQuotationsUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
        return job.Id;
    }

    /// <summary>Un tick del worker, a mano: el hosted service no corre en las pruebas (ver
    /// <see cref="QepApiFactory"/>), así que el orden de los ticks lo decide la prueba.</summary>
    public static async Task<ExportJobRunOutcome> RunExportJobAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ExportJobRunner>()
            .RunNextAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<ExportJob> FindExportJobAsync(
        WebApplicationFactory<Program> factory, Guid jobId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.ExportJobs
            .AsNoTracking()
            .SingleAsync(job => job.Id == jobId, TestContext.Current.CancellationToken);
    }

    /// <summary>Mueve el próximo intento al pasado directo en la base: el backoff es de minutos y
    /// el reloj del host no se corre por prueba. Mismo criterio que BackdateAsync.</summary>
    public static Task MakeExportJobDueAsync(WebApplicationFactory<Program> factory, Guid jobId) =>
        UpdateExportJobAsync(factory, jobId, setters =>
            setters.SetProperty(job => job.NextAttemptAt, DateTimeOffset.UtcNow.AddSeconds(-1)));

    /// <summary>Simula un worker muerto: el lease queda vencido sin que nadie cierre el job.</summary>
    public static Task ExpireExportLeaseAsync(WebApplicationFactory<Program> factory, Guid jobId) =>
        UpdateExportJobAsync(factory, jobId, setters =>
            setters.SetProperty(job => job.LockedUntil, DateTimeOffset.UtcNow.AddSeconds(-1)));

    /// <summary>
    /// Cambia el formato regional del tenant por SQL, como lo haría una pantalla de configuración sin pasar por
    /// ella: sólo se escriben las columnas que vienen (<c>null</c> deja la actual).
    /// </summary>
    public static async Task SetTenantRegionalFormatAsync(
        QepApiFactory factory, Guid tenantId, string? dateFormat = null, string? numberFormat = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE tenancy.tenants
            SET date_format = COALESCE({dateFormat}, date_format),
                number_format = COALESCE({numberFormat}, number_format)
            WHERE id = {tenantId}
            """,
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Politica de campos del cliente del tenant (documento y ciudad x al guardar / al facturar), por SQL como lo
    /// haria una pantalla de configuracion.
    /// </summary>
    public static async Task SetTenantCustomerFieldPolicyAsync(
        QepApiFactory factory,
        Guid tenantId,
        bool documentOnSave,
        bool documentOnBilling,
        bool cityOnSave,
        bool cityOnBilling)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE tenancy.tenants SET
                customer_document_required_on_save = {documentOnSave},
                customer_document_required_on_billing = {documentOnBilling},
                customer_city_required_on_save = {cityOnSave},
                customer_city_required_on_billing = {cityOnBilling}
            WHERE id = {tenantId}
            """,
            TestContext.Current.CancellationToken);
    }

    public static async Task<IReadOnlyList<QuotationsOutboxMessage>> OutboxMessagesAsync(
        WebApplicationFactory<Program> factory, string eventName)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var messages = await dbContext.Outbox
            .AsNoTracking()
            .Where(message => message.EventName == eventName)
            .OrderBy(message => message.OccurredAt)
            .ToListAsync(TestContext.Current.CancellationToken);

        // En el host compartido de una clase (SharedQuotationsHost) la base trae los eventos de las pruebas
        // anteriores: se descartan los que ya estaban cuando esta prueba empezó, y quedan los mismos que vería
        // con una base propia.
        return factory is QepApiFactory { OutboxBaseline: { } baseline }
            ? messages.Where(message => !baseline.Contains(message.Id)).ToList()
            : messages;
    }

    /// <summary>
    /// La clave del objeto en el bucket del Excel que dejó el job: el <c>fileId</c> sale del evento
    /// <c>quotations.export-ready.v1</c> de ese job (la correlación es su id) y la clave, de la fila que Storage registró. Ya no es una
    /// función del id del job: cada intento sube su propio archivo.
    /// </summary>
    public static async Task<string> ExportedFileKeyAsync(WebApplicationFactory<Program> factory, Guid jobId)
    {
        var ready = Assert.Single(
            await OutboxMessagesAsync(factory, "quotations.export-ready.v1"),
            message => message.CorrelationId == jobId.ToString("D", CultureInfo.InvariantCulture));
        using var payload = JsonDocument.Parse(ready.PayloadJson);
        var fileId = payload.RootElement.GetProperty("fileId").GetGuid();

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.Database
            .SqlQuery<string>($"SELECT storage_key AS \"Value\" FROM storage.file_resources WHERE id = {fileId}")
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Los ids del outbox que ya existen: el punto de partida de una prueba en el host compartido.</summary>
    internal static async Task<HashSet<Guid>> OutboxIdsAsync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return (await dbContext.Outbox
            .AsNoTracking()
            .Select(message => message.Id)
            .ToListAsync(TestContext.Current.CancellationToken))
            .ToHashSet();
    }

    // Los workers de Notifications sí corren en el host de pruebas: el correo sale solo, y se
    // espera con plazo, como en InvitationNotificationTests.
    public static async Task<string?> WaitForEmailStatusAsync(
        string connectionString, Guid recipientId, string templateRef)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT status FROM notifications.notifications
                WHERE recipient_id = @recipientId AND template_ref = @templateRef
                """,
                connection);
            command.Parameters.AddWithValue("recipientId", recipientId);
            command.Parameters.AddWithValue("templateRef", templateRef);
            if (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is string status)
            {
                return status;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        }

        return null;
    }

    private static async Task UpdateExportJobAsync(
        WebApplicationFactory<Program> factory,
        Guid jobId,
        Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<ExportJob>> setters)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var updated = await dbContext.ExportJobs
            .Where(job => job.Id == jobId)
            .ExecuteUpdateAsync(setters, TestContext.Current.CancellationToken);
        Assert.Equal(1, updated);
    }

    private sealed record RegisterTenantResponseDto(Guid TenantId, Guid OwnerUserId);

    private sealed record GeographyDepartmentDto(Guid Id, string DivipolaCode, string Name);

    private sealed record GeographyCityDto(Guid Id, string DivipolaCode, string Name, Guid DepartmentId);

    private sealed record ClassificationResponseDto(Guid Id, string Name, string Prefix);

    private sealed record CustomerResponseDto(Guid Id, string Cuc, bool IsActive);

    private sealed record CompanyResponseDto(Guid Id, string Name);

    /// <summary>Devuelve una cabecera de PDF valida y nada mas: lo que estas pruebas
    /// verifican es el flujo, no el documento. El contenido del PDF lo cubre
    /// `QCodePdfRendererTests` contra el contrato del servicio.</summary>
    internal sealed class StubPdfStorage : IQuotationPdfStorage
    {
        /// <summary>Las claves que se le pidió borrar (spec 2026-12-09 §2.7), en orden.</summary>
        public ConcurrentQueue<string> DeletedKeys { get; } = new();

        /// <summary>Con <c>true</c>, borrar falla como una caída de R2: lo usa la prueba del reintento.</summary>
        public bool FailDeletes { get; set; }

        public Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
        {
            if (FailDeletes)
            {
                throw new InvalidOperationException("Simulated R2 failure deleting a quotation PDF.");
            }

            DeletedKeys.Enqueue(storageKey);
            return Task.CompletedTask;
        }

        public void Reset()
        {
            DeletedKeys.Clear();
            FailDeletes = false;
        }

        public Task<string> PublishInvoiceAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string> SaveAsync(
            Guid tenantId,
            QuotationId quotationId,
            byte[] content,
            CancellationToken cancellationToken) =>
            Task.FromResult($"quotations/tenants/{tenantId:N}/{Guid.CreateVersion7():N}.pdf");

        public Task<string> SaveOrderAsync(
            Guid tenantId,
            OrderId orderId,
            byte[] content,
            CancellationToken cancellationToken) =>
            Task.FromResult($"quotations/tenants/{tenantId:N}/orders/{Guid.CreateVersion7():N}.pdf");

        public Task<string> PublishAsync(string storageKey, CancellationToken cancellationToken) =>
            Task.FromResult($"https://assets.example.co/{storageKey}");

        public Task<string> CreateDownloadUrlAsync(
            string storageKey, string downloadFileName, CancellationToken cancellationToken) =>
            Task.FromResult($"https://r2.example.com/{storageKey}?X-Amz-Signature=stub");
    }

    /// <summary>Keeps the last document it was asked to render, so a test can assert what the
    /// mapper sends to the PDF service without rendering anything.</summary>
    public sealed class StubPdfRenderer : IQuotationPdfRenderer
    {
        public QuotationPdfDocument? LastDocument { get; private set; }

        public Task<byte[]> RenderAsync(
            QuotationPdfDocument document, CancellationToken cancellationToken)
        {
            LastDocument = document;
            return Task.FromResult<byte[]>([0x25, 0x50, 0x44, 0x46]);
        }

        /// <summary>Sin documento, como al crear la fábrica (<see cref="QepApiFactory.ResetTestDoubles"/>).</summary>
        public void Reset() => LastDocument = null;
    }

    private sealed record ProductResponseDto(Guid Id, long Version, IReadOnlyList<ProductVariantIdDto> Variants);

    private sealed record ProductVariantIdDto(Guid Id);

    private sealed record TaxRateResponseDto(Guid Id);

    internal sealed record UploadSessionResponseDto(Guid FileResourceId, string UploadUrl, string StorageKey);

    /// <param name="hostedServices">
    /// Con <c>false</c> el host no registra ningún <c>IHostedService</c> (los workers de fondo). Es como arrancan los hosts del
    /// pool (<see cref="QuotationsTestPool"/>): con dieciséis hosts vivos, los workers de todos consultaban el mismo Postgres sin
    /// que ninguna prueba los pidiera.
    /// </param>
    public sealed class QepApiFactory(
        string connectionString,
        bool runExportWorker = false,
        bool publicPaymentProofLinks = false,
        DateTimeOffset? utcNow = null,
        bool hostedServices = true)
        : WebApplicationFactory<Program>
    {
        // Copia del flag para ConfigureWebHost. Si ese método leyera el parámetro, que además
        // inicializa PublicObjectStorage, el compilador avisaría CS9124 (parámetro capturado y usado
        // en un inicializador), y con TreatWarningsAsErrors el build falla.
        private readonly bool _publicPaymentProofLinks = publicPaymentProofLinks;

        /// <summary>Doble de <c>IObjectStorage</c> en memoria, mismo mecanismo que
        /// StorageFlowTests en el propio módulo Storage: la subida real a R2 no existe en un
        /// test, así que este harness sustituye la implementación real por una que guarda los
        /// bytes en un diccionario.</summary>
        public InMemoryObjectStorage ObjectStorage { get; } = new();

        /// <summary>The stub that replaces the PDF service; exposes the last document rendered.</summary>
        public StubPdfRenderer PdfRenderer { get; } = new();

        /// <summary>El almacén de PDF de cotización, sin R2: anota los borrados de la eliminación de una empresa.</summary>
        internal StubPdfStorage PdfStorage { get; } = new();

        /// <summary>Spec 2026-10-13 §7: el interceptor de <see cref="OutboxSaveFailureInterceptor"/>, uno por host. La prueba lo
        /// arma justo antes de la llamada que quiere hacer fallar y lo desarma después.</summary>
        public OutboxSaveFailureInterceptor SaveFailure { get; } = new();

        /// <summary>Doble de <c>IPublicObjectStorage</c> (spec 2026-09-15): el publicador real de
        /// comprobantes copia entre buckets de R2, que en una prueba no existen. Anota las copias y
        /// los borrados para que la prueba los vea. Queda configurado sólo con
        /// <c>publicPaymentProofLinks</c>, como el adaptador real sólo lo está con bucket público.</summary>
        public InMemoryPublicObjectStorage PublicObjectStorage { get; } = new() { IsConfigured = publicPaymentProofLinks };

        /// <summary>Los canales de WhatsApp del tenant (plan 2026-10-21): uno por defecto; la prueba los cambia.</summary>
        public RecordingWhatsAppChannelDirectory WhatsAppChannels { get; } = new();

        /// <summary>Lo que el envío le entregó al sender, sin salir a Zenvia.</summary>
        public RecordingWhatsAppSender WhatsAppSender { get; } = new();

        /// <summary>El canal de correo (spec 2026-12-15 de envío): anota los correos de las cotizaciones de proyecto sin salir a ningún
        /// proveedor, y falla o se retiene por dirección.</summary>
        internal RecordingEmailChannel Email { get; } = new();

        /// <summary>Sólo en el host compartido de una clase: los eventos del outbox que existían cuando empezó la
        /// prueba en curso, que <see cref="OutboxMessagesAsync"/> descarta. <c>null</c> en un host propio.</summary>
        internal IReadOnlySet<Guid>? OutboxBaseline { get; set; }

        /// <summary>Deja los dobles como al crear la fábrica: lo que una prueba anotó o armó en ellos no le llega a la siguiente que
        /// reciba el mismo par del pool. Lo llama el pool al devolver el par (<see cref="QuotationsTestPool"/>).</summary>
        internal void ResetTestDoubles()
        {
            ObjectStorage.Clear();
            PdfRenderer.Reset();
            PdfStorage.Reset();
            SaveFailure.FailWhenSaving = null;
            PublicObjectStorage.Reset();
            WhatsAppChannels.Reset();
            WhatsAppSender.Reset();
            Email.Reset();
            OutboxBaseline = null;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fijado, nunca heredado de appsettings.json: con "infobip" y las claves de Infobip
            // ausentes, NotificationsOptionsValidator falla al arrancar y todas las pruebas de
            // este proyecto mueren antes de llegar a su asercion. SDD-CT-17.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");

            // Fijado, nunca heredado, mismo criterio que Notifications:EmailProvider: con la opción
            // prendida en los user-secrets de quien corre las pruebas y sin bucket público,
            // PaymentProofsOptionsValidator no deja arrancar el host, y todas las pruebas de este
            // proyecto mueren antes de su aserción (spec 2026-09-15, P2). Las pruebas de los
            // comprobantes públicos la prenden con publicPaymentProofLinks, que además fija el bucket
            // público que el validador exige.
            builder.UseSetting(
                "Quotations:PaymentProofs:PublicLinks", _publicPaymentProofLinks ? "true" : "false");
            if (_publicPaymentProofLinks)
            {
                builder.UseSetting("Storage:R2:PublicBucket", "test-public-bucket");
                builder.UseSetting("Storage:R2:PublicBaseUrl", InMemoryPublicObjectStorage.BaseUrl);
            }

            // Fijado, nunca heredado: con un número en los user-secrets de quien corre las pruebas,
            // cada host de este proyecto sembraría la carga de exportación. Las pruebas de la carga lo
            // prenden con WithWebHostBuilder, que se aplica después y gana.
            builder.UseSetting("Seed:ExportLoad:Quotations", "0");

            // Pinned for the same reason: with Seed:Enabled=true in the user-secrets of whoever runs the
            // tests, every host seeds the development tenant at startup. A test that writes the seed tenant's
            // rows first then collides with the seeder, and the seed validator fails startup before the
            // export-load one. The seed tests turn it on with WithWebHostBuilder, which wins.
            builder.UseSetting("Seed:Enabled", "false");

            // Las páginas públicas de proyectos (spec 2026-12-15 de envío) limitan por la IP del visitante, que detrás del ingress de
            // confianza llega en X-Real-IP: con la red del ingress de las pruebas cada cliente público tiene su propia cubeta (mismo
            // valor que SupportPublicHarness). Ningún otro cliente de este harness llega desde esa red.
            builder.UseSetting("ForwardedHeaders:KnownNetworks:0", "10.50.0.0/24");

            builder.ConfigureServices(services =>
            {
                // El envío sale por la conexión de Zenvia del tenant (plan 2026-10-21), y ninguna prueba llama a
                // Zenvia (spec 2026-10-21 D18): el canal y el sender son dobles, sólo de este host.
                services.RemoveAll<IWhatsAppChannelDirectory>();
                services.AddSingleton<IWhatsAppChannelDirectory>(WhatsAppChannels);
                services.RemoveAll<IWhatsAppSender>();
                services.AddSingleton<IWhatsAppSender>(WhatsAppSender);

                services.RemoveAll<IObjectStorage>();
                services.AddSingleton<IObjectStorage>(ObjectStorage);

                // El correo de la cotización de proyecto no sale a ningún proveedor (spec 2026-12-15 de envío): el doble anota cada
                // intento, y la prueba saca de él el enlace que le llegaría al cliente.
                services.RemoveAll<IEmailChannel>();
                services.AddSingleton<IEmailChannel>(Email);

                // Reloj fijo sólo para las pruebas que lo piden (spec 2026-09-17): cortar un instante
                // en días se prueba en la frontera, y el reloj real la cruza cuando quiere. Scoped,
                // igual que SystemClock en PlatformCoreRegistration.AddPlatformCore.
                if (utcNow is { } fixedNow)
                {
                    services.RemoveAll<IClock>();
                    services.AddScoped<IClock>(_ => new FixedClock(fixedNow));
                }

                // El publicador real de comprobantes copia al bucket público de R2 por este puerto
                // (spec 2026-09-15); acá las copias quedan en memoria, donde la prueba las ve. El
                // adaptador real llamaría a S3 aunque el bucket no esté configurado.
                services.RemoveAll<IPublicObjectStorage>();
                services.AddSingleton<IPublicObjectStorage>(PublicObjectStorage);

                // El renderer real hace un POST a `qcode-pdf`. Sin sustituirlo, en cuanto el
                // envio genere el PDF estas pruebas saldrian a la red: lentas, dependientes de
                // un servicio ajeno, y consumiendo la cuota de una API key real. Mismo criterio
                // que `IObjectStorage`, que tampoco habla con R2 aca.
                services.RemoveAll<IQuotationPdfRenderer>();
                services.AddSingleton<IQuotationPdfRenderer>(PdfRenderer);

                // El adaptador real copia al bucket publico de R2 y falla si no esta
                // configurado -- que es el caso aca, y a proposito: un envio que no puede
                // publicar el PDF no debe darse por bueno. Estas pruebas no ejercitan R2.
                services.RemoveAll<IQuotationPdfStorage>();
                services.AddSingleton<IQuotationPdfStorage>(PdfStorage);

                // Spec 2026-10-13 §7: se suma a la configuración que dejó AddQuotationsInfrastructure (EF Core 9+ compone las
                // dos), así que llega al DbContext del request y también al de IQuotationSendFailureLog. Desarmado no hace nada.
                services.ConfigureDbContext<QuotationsDbContext>(options => options.AddInterceptors(SaveFailure));

                // El worker de exportaciones toma jobs cada 5 s por su cuenta: en una prueba
                // competiría con el tick que la prueba corre a mano (RunExportJobAsync) y la
                // volvería no determinista. Sólo lo deja la prueba que ejerce el worker.
                if (!runExportWorker)
                {
                    var exportWorkers = services
                        .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                            && descriptor.ImplementationType == typeof(ExportJobWorker))
                        .ToList();
                    foreach (var descriptor in exportWorkers)
                    {
                        services.Remove(descriptor);
                    }
                }
            });

            if (!hostedServices)
            {
                builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
            }
        }
    }

    public sealed class InMemoryObjectStorage : IObjectStorage
    {
        // Concurrente desde el 2026-09-16: PaymentProofMoveWorker corre en el host cada 3 s y borra
        // temporales mientras la prueba sube y lee (hallazgo 9 del plan).
        private readonly ConcurrentDictionary<string, byte[]> _objects = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _contentTypes = new(StringComparer.Ordinal);

        public Task<Uri> CreatePresignedUploadUrlAsync(
            string key, string contentType, CancellationToken cancellationToken) =>
            Task.FromResult(new Uri($"https://r2.test/{key}"));

        public Task<Uri> CreatePresignedDownloadUrlAsync(
            string key, string? downloadFileName, CancellationToken cancellationToken) =>
            Task.FromResult(new Uri($"https://r2.test/{key}"));

        public Task<Uri> CreatePresignedDownloadUrlAsync(
            string key,
            TimeSpan expiry,
            string? downloadFileName,
            CancellationToken cancellationToken) =>
            Task.FromResult(new Uri($"https://r2.test/{key}"));

        public string ChecksumOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

        public Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken)
        {
            if (!_objects.TryGetValue(key, out var content))
            {
                return Task.FromResult<StoredObject?>(null);
            }

            var checksum = Convert.ToHexStringLower(SHA256.HashData(content));
            return Task.FromResult<StoredObject?>(new StoredObject(content.LongLength, checksum));
        }

        public Task DeleteAsync(string key, CancellationToken cancellationToken)
        {
            _objects.TryRemove(key, out _);
            return Task.CompletedTask;
        }

        public Task PromoteAsync(
            string sourceKey,
            string destinationKey,
            string expectedChecksum,
            CancellationToken cancellationToken)
        {
            _objects[destinationKey] = _objects[sourceKey].ToArray();
            return Task.CompletedTask;
        }

        public Task<byte[]> DownloadAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(_objects[key].ToArray());

        public Task UploadAsync(
            string key, byte[] content, string contentType, CancellationToken cancellationToken)
        {
            _objects[key] = content.ToArray();
            _contentTypes[key] = contentType;
            return Task.CompletedTask;
        }

        // Spec 2026-10-09 §6.6: el camino por stream guarda lo mismo que el de byte[].
        public async Task UploadAsync(
            string key, Stream content, long contentLength, string contentType, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            _objects[key] = buffer.ToArray();
            _contentTypes[key] = contentType;
        }

        public Task<StoredObjectStream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(_objects.TryGetValue(key, out var bytes)
                ? new StoredObjectStream(
                    new MemoryStream(bytes),
                    _contentTypes.TryGetValue(key, out var contentType) ? contentType : "application/octet-stream",
                    bytes.LongLength)
                : null);

        public void Upload(string key, byte[] content) => _objects[key] = content.ToArray();

        public bool Exists(string key) => _objects.ContainsKey(key);

        /// <summary>Vacío, como al crear la fábrica (<see cref="QepApiFactory.ResetTestDoubles"/>).</summary>
        public void Clear()
        {
            _objects.Clear();
            _contentTypes.Clear();
        }
    }

    /// <summary>Spec 2026-10-13 §7: hace fallar el SaveChanges que intenta guardar un evento dado del outbox, después de que el
    /// handler lo publicó. Con eso la prueba ve que el cambio y su evento se guardan juntos o ninguno. Desarmado
    /// (<see cref="FailWhenSaving"/> en <c>null</c>) no hace nada, así que puede quedar registrado en todos los hosts.</summary>
    public sealed class OutboxSaveFailureInterceptor : SaveChangesInterceptor
    {
        /// <summary>El <c>event_name</c> cuyo SaveChanges tiene que fallar; <c>null</c> lo desarma.</summary>
        public string? FailWhenSaving { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(eventData);
            if (FailWhenSaving is { } eventName && eventData.Context is { } context
                && context.ChangeTracker.Entries<QuotationsOutboxMessage>().Any(entry =>
                    entry.State == EntityState.Added && string.Equals(entry.Entity.EventName, eventName, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"Simulated failure while saving '{eventName}'.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>
    /// El bucket público en memoria (spec 2026-09-15). Anota cada copia y cada borrado de los
    /// comprobantes de pago, y puede fallar a propósito en una copia para ejercer el rollback de P7.
    /// <see cref="GetUrl"/> arma la URL con <see cref="BaseUrl"/>, como R2PublicObjectStorage con
    /// Storage:R2:PublicBaseUrl.
    /// </summary>
    public sealed class InMemoryPublicObjectStorage : IPublicObjectStorage
    {
        public Task UploadAsync(string publicKey, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken) => Task.CompletedTask;

        public const string BaseUrl = "https://assets.qep.test";

        // Concurrente desde D19 (spec 2026-09-16): PaymentProofDetachProcessor borra copias desde el hilo
        // de PaymentProofMoveWorker mientras la prueba lee.
        private readonly ConcurrentDictionary<string, string> _copies = new(StringComparer.Ordinal);
        private int _copyAttempts;

        /// <summary>El intento de copia (desde 1, contando todos los del host) que falla; null si
        /// ninguno.</summary>
        public int? FailingCopyAttempt { get; set; }

        /// <summary>Las copias que siguen en el bucket: clave pública → clave privada de origen.</summary>
        public IReadOnlyDictionary<string, string> Copies => _copies;

        public ConcurrentQueue<string> DeletedKeys { get; } = new();

        /// <summary>Como R2PublicObjectStorage, configurado sólo con bucket público: la factoría lo
        /// prende con <c>publicPaymentProofLinks</c>, que además fija el bucket. Apagado, lo que lo
        /// consulta —la URL pública de las imágenes de producto, por ejemplo— se porta como en CI,
        /// sin bucket público.</summary>
        public bool IsConfigured { get; init; }

        public Task CopyFromPrivateAsync(
            string privateKey, string publicKey, CancellationToken cancellationToken)
        {
            _copyAttempts++;
            if (_copyAttempts == FailingCopyAttempt)
            {
                throw new InvalidOperationException("Simulated failure copying to the public bucket.");
            }

            _copies[publicKey] = privateKey;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string publicKey, CancellationToken cancellationToken)
        {
            _copies.TryRemove(publicKey, out _);
            DeletedKeys.Enqueue(publicKey);
            return Task.CompletedTask;
        }

        /// <summary>Si la copia sigue en el bucket: PaymentProofMoveProcessor lo pregunta antes de borrar
        /// el temporal (revisión final, I1).</summary>
        public Task<bool> ExistsAsync(string publicKey, CancellationToken cancellationToken) =>
            Task.FromResult(_copies.ContainsKey(publicKey));

        public string GetUrl(string publicKey) => $"{BaseUrl}/{publicKey}";

        /// <summary>Sin copias, sin borrados, sin falla armada y con la cuenta de intentos en cero, como al crear la fábrica
        /// (<see cref="QepApiFactory.ResetTestDoubles"/>). <see cref="IsConfigured"/> no cambia: es de la fábrica.</summary>
        public void Reset()
        {
            _copies.Clear();
            DeletedKeys.Clear();
            _copyAttempts = 0;
            FailingCopyAttempt = null;
        }

        /// <summary>Las copias vigentes bajo el prefijo, en una sola página. La reconciliación de
        /// Storage no corre en estas pruebas (su intervalo es de horas): existe porque el puerto lo
        /// pide.</summary>
        public Task<PublicObjectPage> ListAsync(
            string prefix, string? continuationToken, CancellationToken cancellationToken) =>
            Task.FromResult(new PublicObjectPage(
                _copies.Keys
                    .Where(key => key.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(key => new PublicStoredObject(key, DateTimeOffset.UtcNow))
                    .ToArray(),
                ContinuationToken: null));
    }

    /// <summary>El reloj de <see cref="QepApiFactory"/> cuando la prueba pide <c>utcNow</c>.</summary>
    public sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }
}
