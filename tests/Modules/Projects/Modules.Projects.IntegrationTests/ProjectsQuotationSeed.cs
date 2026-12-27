using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Infrastructure.Persistence;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// La siembra de las pruebas de crear proyectos (spec 2026-12-19): cuatro miembros con roles reales, un cliente, una cotización de
/// proyecto con su plan y su aprobación. Todo es dato inventado y fijo. Quién es elegible se calcula con los roles de la base y no
/// con el stub, así que los miembros se siembran con roles de verdad (calco de <c>QuotationsApiHarness.SeedMemberAsync</c> y
/// <c>SeedCustomRoleAsync</c>).
/// </summary>
internal static class ProjectsQuotationSeed
{
    public sealed record Member(Guid MembershipId, Guid UserId, string Name, string Email);

    /// <summary>«Lina Líder» (admin: líder y quien crea la cotización), «Walter Trabajador» (un rol propio que sólo concede
    /// <c>projects.work</c>), «Ada Asesora» (advisor: ni trabaja ni gestiona) y «Sara Suspendida» (admin, suspendida).</summary>
    public sealed record Members(Member Lead, Member Worker, Member Advisor, Member Suspended);

    public static Task<int> ExecuteSqlAsync(QepApiFactory factory, string sql) =>
        ExecuteAsync(factory, context => context.Database.ExecuteSqlRawAsync(sql, TestContext.Current.CancellationToken));

    public static async Task<int> ExecuteAsync(QepApiFactory factory, Func<ProjectsDbContext, Task<int>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ProjectsDbContext>());
    }

    public static async Task<Member> SeedMemberAsync(
        QepApiFactory factory, string displayName, string email, string state = "Active", params string[] roles)
    {
        var membershipId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var roleList = string.Join(", ", roles.Select(role => $"'{role}'"));
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO identity.users (id, email, status, created_at, updated_at)
            VALUES ('{userId}', '{email}', 'Active', now(), now())
            """);
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO tenancy.memberships (id, user_id, tenant_id, state, roles, origin, invited_at, accepted_at, expires_at, version, created_at, updated_at, display_name)
            VALUES ('{membershipId}', '{userId}', '{TenantId}', '{state}', ARRAY[{roleList}]::text[], 'invitation', now(), now(), now() + interval '3 days', 1, now(), now(), '{displayName}')
            """);
        return new Member(membershipId, userId, displayName, email);
    }

    /// <summary>Un rol propio del tenant con esos permisos, guardado directo.</summary>
    public static async Task SeedCustomRoleAsync(
        QepApiFactory factory, string key, string displayName, params string[] permissions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IRoleRepository>().Add(
            Modules.Authorization.Domain.Role.Create(
                Modules.Authorization.Domain.RoleId.New(),
                Guid.Parse(TenantId),
                key,
                displayName,
                string.Empty,
                permissions,
                DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IAuthorizationUnitOfWork>()
            .SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<Members> SeedMembersAsync(QepApiFactory factory)
    {
        await SeedCustomRoleAsync(factory, "board_worker", "Trabajador del tablero", Modules.Projects.Application.ProjectsPermissions.Work);
        return new Members(
            await SeedMemberAsync(factory, "Lina Líder", "lina.lider@example.com", "Active", "admin"),
            await SeedMemberAsync(factory, "Walter Trabajador", "walter.trabajador@example.com", "Active", "board_worker"),
            await SeedMemberAsync(factory, "Ada Asesora", "ada.asesora@example.com", "Active", "advisor"),
            await SeedMemberAsync(factory, "Sara Suspendida", "sara.suspendida@example.com", "Suspended", "admin"));
    }

    // Ids fijos del alcance sembrado: los esperados de las pruebas son literales, no se calculan con el código bajo prueba.
    public static readonly Guid DiscoveryPhase = Guid.Parse("01900000-0000-7000-8000-000000000c01");
    public static readonly Guid MobilePhase = Guid.Parse("01900000-0000-7000-8000-000000000c02");
    public static readonly Guid IntegrationsPhase = Guid.Parse("01900000-0000-7000-8000-000000000c03");
    public static readonly Guid WorkshopsItem = Guid.Parse("01900000-0000-7000-8000-000000000d01");
    public static readonly Guid ProcessMapItem = Guid.Parse("01900000-0000-7000-8000-000000000d02");
    public static readonly Guid AppItem = Guid.Parse("01900000-0000-7000-8000-000000000d03");
    public static readonly Guid ConnectorItem = Guid.Parse("01900000-0000-7000-8000-000000000d04");
    public static readonly Guid TrainingItem = Guid.Parse("01900000-0000-7000-8000-000000000d05");
    public static readonly Guid DevelopmentRole = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    public static readonly Guid DevelopmentServiceType = Guid.Parse("01900000-0000-7000-8000-000000000e01");
    public static readonly Guid MobileServiceType = Guid.Parse("01900000-0000-7000-8000-000000000e02");

    /// <summary>Precios trampa: no deben aparecer en ninguna respuesta de Proyectos, salvo el del ítem, que la rentabilidad (tarjeta 673) muestra
    /// sumado por fase y sólo con <c>projects.billing.manage</c>.</summary>
    public const decimal TrapItemValue = 1234567m;

    public const decimal TrapPhasePrice = 7654321m;

    // Las opciones de QuotationsDbContext (Web y enums por nombre), las mismas con que el DbContext lee el jsonb.
    private static readonly JsonSerializerOptions QuotationsJson =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public sealed record SeededQuotation(Guid Id, string Number);

    private static ProjectPlanItem PlanItem(Guid id, string text, Guid serviceType) =>
        new(id, text, null, [new ProjectPlanEstimate(DevelopmentRole, 8m)], serviceType, TrapItemValue);

    /// <summary>El plan del seed: «Descubrimiento» (obligatoria), «App móvil» e «Integraciones» (opcionales) y el ítem suelto «Capacitación».</summary>
    public static ProjectPlan SeedPlan(
        Guid estimatorMemberId,
        ProjectQuotationStage stage = ProjectQuotationStage.Ready,
        Guid? developmentServiceType = null,
        Guid? mobileServiceType = null) => new(
        "Portal de pacientes",
        "Un portal para que los pacientes agenden sus citas.",
        estimatorMemberId,
        new DateOnly(2027, 2, 1),
        stage,
        ProjectPlanScope.Create(
            [
                new ProjectPlanPhase(
                    DiscoveryPhase, "Descubrimiento", false,
                    [PlanItem(WorkshopsItem, "Talleres con el cliente", developmentServiceType ?? DevelopmentServiceType), PlanItem(ProcessMapItem, "Mapa de procesos", developmentServiceType ?? DevelopmentServiceType)],
                    TrapPhasePrice),
                new ProjectPlanPhase(
                    MobilePhase, "App móvil", true, [PlanItem(AppItem, "App iOS y Android", mobileServiceType ?? MobileServiceType)], TrapPhasePrice),
                new ProjectPlanPhase(
                    IntegrationsPhase, "Integraciones", true, [PlanItem(ConnectorItem, "Conector con el ERP", mobileServiceType ?? MobileServiceType)], TrapPhasePrice),
            ],
            [PlanItem(TrainingItem, "Capacitación", developmentServiceType ?? DevelopmentServiceType)],
            "El cliente aporta el contenido.",
            "No incluye hosting."));

    public static string[] QuotationClientPermissions =>
    [
        Modules.Quotations.Application.QuotationsPermissions.QuotationRead,
        Modules.Quotations.Application.QuotationsPermissions.QuotationManage,
        Modules.Customers.Application.CustomersPermissions.CustomerRead,
        Modules.Customers.Application.CustomersPermissions.CustomerManage,
        Modules.Customers.Application.CustomersPermissions.ClassificationRead,
        Modules.Customers.Application.CustomersPermissions.ClassificationManage,
        Modules.Projects.Application.ProjectsPermissions.Read,
        Modules.Projects.Application.ProjectsPermissions.Manage,
    ];

    /// <summary>El cliente de «Lina Líder»: quien crea la cotización (<c>QuotationAdvisorResolver</c> exige su membresía activa).</summary>
    public static HttpClient CreateLeadClient(QepApiFactory factory, Members members) =>
        CreateClient(factory, members.Lead.UserId.ToString(), TenantId, QuotationClientPermissions);

    /// <summary>Un cliente activo «Verde Esencial S.A.S.» por la API de clientes (copia de <c>QuotationsApiHarness.CreateActiveCustomerAsync</c>).</summary>
    public static async Task<Guid> CreateCustomerAsync(HttpClient client)
    {
        var departments = await client.GetFromJsonAsync<List<JsonElement>>("/api/v1/departments", TestContext.Current.CancellationToken);
        Assert.NotNull(departments);
        Guid? cityId = null;
        foreach (var department in departments)
        {
            var cities = await client.GetFromJsonAsync<List<JsonElement>>(
                $"/api/v1/cities?departmentId={department.GetProperty("id").GetGuid()}", TestContext.Current.CancellationToken);
            if (cities is { Count: > 0 })
            {
                cityId = cities[0].GetProperty("id").GetGuid();
                break;
            }
        }

        Assert.NotNull(cityId);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        using var classification = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/customers/classifications",
            new { name = $"Mediano-{suffix}", prefix = $"C{suffix}" },
            TestContext.Current.CancellationToken);
        classification.EnsureSuccessStatusCode();
        var classificationId = (await classification.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("id").GetGuid();

        using var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/customers",
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = $"900.{Random.Shared.Next(100, 999)}.{Random.Shared.Next(100, 999)}-1",
                phone = "310 935 2187",
                email = "compras@verde.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                personType = (string?)null,
                cityId,
                classificationId,
                withRetention = false,
                vatSurplus = false,
                withholdingTaxRateIds = Array.Empty<Guid>(),
            },
            TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetGuid();
    }

    /// <summary>Crea por la API de cotizaciones de proyecto una cotización «Portal de pacientes» (en borrador, en estimación) y le pone por
    /// SQL el plan del seed, con ids fijos y precios trampa: ninguna ruta de Quotations escribe esos ids ni los deja en este estado.</summary>
    public static async Task<SeededQuotation> CreateQuotationWithPlanAsync(
        QepApiFactory factory, HttpClient leadClient, Members members, Guid customerId)
    {
        using var response = await leadClient.PostAsJsonAsync(
            $"/api/v1/tenants/{TenantId}/projects/quotations",
            new
            {
                clientId = customerId,
                name = "Portal de pacientes",
                clientRequest = "Un portal para que los pacientes agenden sus citas.",
                leadMemberId = members.Lead.MembershipId,
                estimatorMemberId = members.Worker.MembershipId,
                promisedOn = "2027-02-01",
            },
            TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == System.Net.HttpStatusCode.Created, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var created = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var id = created.GetProperty("id").GetGuid();
        await SetPlanAsync(factory, id, SeedPlan(members.Worker.MembershipId));
        return new SeededQuotation(id, created.GetProperty("quotationNumber").GetString()!);
    }

    /// <summary>Pone el plan por SQL con la forma camelCase que serializa el <c>DbContext</c> y los espejos coherentes con él.</summary>
    public static async Task SetPlanAsync(QepApiFactory factory, Guid quotationId, ProjectPlan plan)
    {
        var json = JsonSerializer.Serialize(plan, QuotationsJson);
        var stage = plan.Stage.ToString();
        var updated = await ExecuteAsync(factory, context => context.Database.ExecuteSqlAsync(
            $"""
            UPDATE quotations.quotations
            SET project_plan = {json}::jsonb, project_stage = {stage}, project_name = {plan.Name},
                project_estimator_id = {plan.EstimatorMemberId}
            WHERE id = {quotationId}
            """,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, updated);
    }

    /// <summary>La aprobación por SQL: estado <c>Approved</c>, <c>project_approval</c> con «App móvil» como única fase opcional aceptada y, desde la
    /// tarjeta 638, un precio <c>Fixed</c> sin hitos ni exigencia del anticipo: una cotización aprobada siempre tiene precio y el tablero lo lee.</summary>
    public static async Task ApproveAsync(QepApiFactory factory, Guid quotationId)
    {
        var approval = new ProjectApproval(
            new DateOnly(2027, 1, 15),
            ProjectApprovalChannel.Email,
            null,
            new DateTimeOffset(2027, 1, 15, 10, 0, 0, TimeSpan.Zero),
            [MobilePhase],
            [],
            null);
        var json = JsonSerializer.Serialize(approval, QuotationsJson);
        var pricing = new ProjectPricing(
            ProjectPricingMode.PerPhase,
            null,
            null,
            ProjectBillingMode.Fixed,
            [],
            [],
            new ProjectSupport(0, null, null),
            [],
            ProjectClientViewSettings.Default);
        var pricingJson = JsonSerializer.Serialize(pricing, QuotationsJson);
        var updated = await ExecuteAsync(factory, context => context.Database.ExecuteSqlAsync(
            $"""
            UPDATE quotations.quotations
            SET status = 'Approved', project_plan_pricing = {pricingJson}::jsonb, project_approval = {json}::jsonb
            WHERE id = {quotationId}
            """,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, updated);
    }

    // Ids fijos de los hitos del plan de pagos sembrado (el de «App móvil» es el de su fase, como lo deja Quotation.ApproveProject).
    public static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    public static readonly Guid DiscoveryDeliveryMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    public static readonly Guid ClosingMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b03");

    /// <summary>Monto trampa: está en <c>project_plan_pricing</c> y nunca debe salir en el plan de cobro, que lee sólo lo congelado.</summary>
    public const decimal TrapMilestoneAmount = 4444444m;

    /// <summary>
    /// La aprobación con precio y plan de pagos (tarjeta 631), por SQL: <c>status</c>, <c>currency</c> (USD, distinta de la COP de la empresa para
    /// que se note de dónde sale), <c>project_plan_pricing</c> y <c>project_approval</c>. <c>Fixed</c> siembra los cuatro hitos y el soporte de la
    /// tabla del spec; <c>Executed</c>, sólo el anticipo del 20 %. En <c>project_plan_pricing</c> los mismos ids llevan nombres y montos trampa.
    /// <see cref="ApproveAsync"/> no cambia. <paramref name="closingTrigger"/> (tarjeta 633) es el disparador de «Cierre»: por defecto la fecha
    /// 2027-03-31 de la 631; con <see cref="ProjectMilestoneTrigger.Closing"/> el hito no lleva fecha. <paramref name="supportDays"/>
    /// (tarjeta 806) son los días de soporte cotizados en <c>project_plan_pricing</c>, con un precio; 0 es sin soporte cotizado.
    /// </summary>
    public static async Task<Guid> ApproveWithBillingAsync(
        QepApiFactory factory,
        Guid quotationId,
        ProjectBillingMode mode,
        ProjectMilestoneTrigger closingTrigger = ProjectMilestoneTrigger.Date,
        bool advanceRequired = false,
        IReadOnlyList<ProjectRoleRate>? rates = null,
        int? cutDay = null,
        string currency = "USD",
        bool chargesVat = true,
        IReadOnlyList<ProjectServiceTypeSnapshot>? serviceTypes = null,
        int supportDays = 0)
    {
        var company = await ProjectsApiHarness.SeedCompanyAsync(
            factory, Guid.Parse(TenantId), chargesVat, accountCurrencies: [currency]);
        var fixedMode = mode == ProjectBillingMode.Fixed;
        var trapMilestones = new[] { AdvanceMilestone, DiscoveryDeliveryMilestone, ClosingMilestone }
            .Select(id => new ProjectMilestone(
                id, "Hito trampa", ProjectMilestoneTrigger.Closing, null, null, ProjectMilestoneUnit.Amount, TrapMilestoneAmount))
            .ToList();
        var pricing = new ProjectPricing(
            ProjectPricingMode.PerPhase,
            null,
            null,
            mode,
            rates ?? [],
            serviceTypes ?? [],
            new ProjectSupport(supportDays, supportDays > 0 ? 500000m : null, null),
            trapMilestones,
            ProjectClientViewSettings.Default,
            cutDay,
            advanceRequired);
        List<ProjectApprovedMilestone> milestones =
        [
            new(AdvanceMilestone, "Anticipo", ProjectMilestoneTrigger.Approval, null, null,
                ProjectMilestoneUnit.Percent, fixedMode ? 40m : 20m,
                fixedMode ? 4000000m : 2000000m, fixedMode ? 3000000m : 2000000m, fixedMode ? 1000000m : 0m, fixedMode ? 570000m : 380000m,
                [new ProjectRateBase(19, fixedMode ? 3000000m : 2000000m)]),
        ];
        if (fixedMode)
        {
            milestones.Add(new(
                DiscoveryDeliveryMilestone, "Entrega de Descubrimiento", ProjectMilestoneTrigger.PhaseDelivery, DiscoveryPhase, null,
                ProjectMilestoneUnit.Amount, 5000000m, 5000000m, 5000000m, 0m, 950000m, [new ProjectRateBase(19, 5000000m)]));
            milestones.Add(new(
                ClosingMilestone, "Cierre", closingTrigger, null,
                closingTrigger == ProjectMilestoneTrigger.Date ? new DateOnly(2027, 3, 31) : null,
                ProjectMilestoneUnit.Percent, 10m, 1000000m, 0m, 1000000m, 0m, []));
            milestones.Add(new(
                MobilePhase, "App móvil", ProjectMilestoneTrigger.PhaseDelivery, MobilePhase, null,
                ProjectMilestoneUnit.Amount, 2000000m, 2000000m, 2000000m, 0m, 380000m, [new ProjectRateBase(19, 2000000m)]));
        }

        var approval = new ProjectApproval(
            new DateOnly(2027, 1, 15),
            ProjectApprovalChannel.Email,
            null,
            new DateTimeOffset(2027, 1, 15, 10, 0, 0, TimeSpan.Zero),
            fixedMode ? [MobilePhase] : [],
            milestones,
            fixedMode ? new ProjectMilestoneAmount(null, 500000m, 500000m, 0m, 95000m, null) : null);
        var pricingJson = JsonSerializer.Serialize(pricing, QuotationsJson);
        var approvalJson = JsonSerializer.Serialize(approval, QuotationsJson);
        var updated = await ExecuteAsync(factory, context => context.Database.ExecuteSqlAsync(
            $"""
            UPDATE quotations.quotations
            SET status = 'Approved', currency = {currency}, project_plan_pricing = {pricingJson}::jsonb, project_approval = {approvalJson}::jsonb,
                billing_company_id = {company}, billing_bank_name = 'Bancolombia', billing_account_number = {"100-" + currency},
                billing_account_currency = {currency}, billing_company_country = 'CO', billing_company_charges_vat = {chargesVat}
            WHERE id = {quotationId}
            """,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, updated);
        return company;
    }

    /// <summary>Como <see cref="SetUpApprovedAsync"/>, pero con la aprobación de <see cref="ApproveWithBillingAsync"/>.</summary>
    public static async Task<Setup> SetUpApprovedWithBillingAsync(
        QepApiFactory factory,
        ProjectBillingMode mode,
        ProjectMilestoneTrigger closingTrigger = ProjectMilestoneTrigger.Date,
        bool advanceRequired = false,
        IReadOnlyList<ProjectRoleRate>? rates = null,
        int? cutDay = null,
        string currency = "USD",
        int supportDays = 0)
    {
        var members = await SeedMembersAsync(factory);
        var lead = CreateLeadClient(factory, members);
        var customerId = await CreateCustomerAsync(lead);
        var quotation = await CreateQuotationWithPlanAsync(factory, lead, members, customerId);
        await ApproveWithBillingAsync(
            factory, quotation.Id, mode, closingTrigger, advanceRequired, rates, cutDay, currency, supportDays: supportDays);
        return new Setup(members, lead, customerId, quotation);
    }

    /// <summary>Todo lo sembrado para una prueba: los cuatro miembros, el cliente de «Lina Líder» y una cotización aprobada del seed.</summary>
    public sealed record Setup(Members Members, HttpClient Lead, Guid CustomerId, SeededQuotation Quotation) : IDisposable
    {
        public void Dispose() => Lead.Dispose();
    }

    public static async Task<Setup> SetUpApprovedAsync(QepApiFactory factory)
    {
        var members = await SeedMembersAsync(factory);
        var lead = CreateLeadClient(factory, members);
        var customerId = await CreateCustomerAsync(lead);
        var quotation = await CreateQuotationWithPlanAsync(factory, lead, members, customerId);
        await ApproveAsync(factory, quotation.Id);
        return new Setup(members, lead, customerId, quotation);
    }
}
