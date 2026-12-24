using System.Net;
using System.Text.Json;
using BuildingBlocks.Domain.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using ProjectTaxedBase = Modules.Projects.Domain.ProjectTaxedBase;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-22 (tarjeta 631), pasos 6 a 8: <c>GET /projects/{id}/billing</c> contra Postgres. Los esperados son los literales de la
/// siembra de <see cref="ProjectsQuotationSeed.ApproveWithBillingAsync"/>, no lo que calcula el código.</summary>
public sealed class ProjectBillingApiTests
{
    internal static string BillingUrl(Guid projectId, string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/{projectId}/billing";

    internal static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>El proyecto de la cotización sembrada, creado por <c>POST /from-quotation</c> con quien gestiona proyectos.</summary>
    internal static async Task<Guid> CreateProjectAsync(QepApiFactory factory, Setup setup)
    {
        using var manager = CreateManager(factory);
        using var response = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        return (await JsonOfAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task WithoutBillingManageTheBillingIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        // Con todo lo demás de Proyectos, pero sin el permiso del dinero: frena la política de la ruta y el cuerpo viene vacío (como en las
        // demás rutas), así que se afirma el status; el código lo afirma la prueba del handler.
        using var client = CreateClient(
            factory, SubjectId, TenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage, ProjectsPermissions.Work);

        using var response = await SendAsync(
            client, HttpMethod.Get, BillingUrl(Guid.CreateVersion7()), evidenceFile: "projects_billing_forbidden.json");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AnotherTenantInTheRouteIs403Never404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        // Quien opera en el otro tenant, con el permiso, y apunta a la ruta de éste: 403, nunca 404.
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var response = await SendAsync(
            outsider, HttpMethod.Get, BillingUrl(Guid.CreateVersion7()),
            evidenceFile: "projects_billing_other_tenant_forbidden.json");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task AnUnknownProjectIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateBillingClient(factory);

        using var response = await SendAsync(
            client, HttpMethod.Get, BillingUrl(Guid.CreateVersion7()), evidenceFile: "projects_billing_not_found.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task TheMilestonesAreTheOnesFrozenAtApproval()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        // Sólo projects.billing.manage: el plan de cobro no depende de projects.read ni de projects.manage.
        using var client = CreateBillingClient(factory);

        using var response = await SendAsync(
            client, HttpMethod.Get, BillingUrl(projectId), evidenceFile: "projects_billing_fixed.json");

        var body = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("Fixed", body.GetProperty("billingMode").GetString());
        Assert.Equal("USD", body.GetProperty("currency").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("cutDay").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("nextCutOn").ValueKind);
        var milestones = body.GetProperty("milestones").EnumerateArray().ToList();
        Assert.Equal(
            [AdvanceMilestone, DiscoveryDeliveryMilestone, ClosingMilestone, MobilePhase],
            milestones.Select(milestone => milestone.GetProperty("id").GetGuid()));
        Assert.Equal(
            ["Anticipo", "Entrega de Descubrimiento", "Cierre", "App móvil"],
            milestones.Select(milestone => milestone.GetProperty("name").GetString()));
        Assert.Equal(
            ["Approval", "PhaseDelivery", "Date", "PhaseDelivery"],
            milestones.Select(milestone => milestone.GetProperty("trigger").GetString()));
        Assert.Equal(
            [null, DiscoveryPhase, null, MobilePhase],
            milestones.Select(milestone => milestone.GetProperty("phaseId").ValueKind == JsonValueKind.Null
                ? (Guid?)null
                : milestone.GetProperty("phaseId").GetGuid()));
        Assert.Equal(
            [null, null, "2027-03-31", null], milestones.Select(milestone => milestone.GetProperty("date").GetString()));
        Assert.Equal(
            [40m, null, 10m, null],
            milestones.Select(milestone => milestone.GetProperty("percent").ValueKind == JsonValueKind.Null
                ? (decimal?)null
                : milestone.GetProperty("percent").GetDecimal()));
        Assert.Equal([4000000m, 5000000m, 1000000m, 2000000m], Decimals(milestones, "base"));
        Assert.Equal([3000000m, 5000000m, 0m, 2000000m], Decimals(milestones, "taxableBase"));
        Assert.Equal([1000000m, 0m, 1000000m, 0m], Decimals(milestones, "exemptBase"));
        Assert.Equal([570000m, 950000m, 0m, 380000m], Decimals(milestones, "taxAmount"));
        Assert.Equal([4570000m, 5950000m, 1000000m, 2380000m], Decimals(milestones, "total"));
        Assert.All(milestones, milestone => Assert.Equal(JsonValueKind.Null, milestone.GetProperty("chargeId").ValueKind));
        var support = body.GetProperty("support");
        Assert.Equal(500000m, support.GetProperty("base").GetDecimal());
        Assert.Equal(500000m, support.GetProperty("taxableBase").GetDecimal());
        Assert.Equal(0m, support.GetProperty("exemptBase").GetDecimal());
        Assert.Equal(95000m, support.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(595000m, support.GetProperty("total").GetDecimal());
        Assert.Equal(JsonValueKind.Null, support.GetProperty("chargeId").ValueKind);
        Assert.Equal(0, body.GetProperty("charges").GetArrayLength());
        var totals = body.GetProperty("totals");
        Assert.Equal(12500000m, totals.GetProperty("agreed").GetDecimal());
        Assert.Equal(0m, totals.GetProperty("charged").GetDecimal());
        Assert.Equal(0m, totals.GetProperty("paid").GetDecimal());
        Assert.Equal(12500000m, totals.GetProperty("pending").GetDecimal());
        Assert.Equal(0, totals.GetProperty("otherCurrencies").GetArrayLength());
        // Con todo pendiente, la raíz ofrece marcar o anular un hito y marcar el soporte (tarjeta 633).
        Assert.Equal(
            ["ChargeMilestone", "VoidMilestone", "ChargeSupport", "EditBillingSettings"],
            body.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        Assert.Equal(0, body.GetProperty("version").GetInt32());
        // Ningún nombre ni monto trampa de project_plan_pricing sale.
        var text = await BodyAsync(response);
        Assert.DoesNotContain("Hito trampa", text, StringComparison.Ordinal);
        Assert.DoesNotContain(TrapMilestoneAmount.ToString(System.Globalization.CultureInfo.InvariantCulture), text, StringComparison.Ordinal);
    }

    // Tarjeta 731: lo que se congeló al aprobar llega al cobro. No viaja en ningún DTO: se lee de donde lo leerá la factura.
    [Fact]
    public async Task TheApprovedBreakdownReachesTheCharge()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = ProjectChargesApiTests.CreateBiller(factory, setup);

        var charged = await ProjectChargesApiTests.ChargeAsync(biller, projectId, DiscoveryDeliveryMilestone);

        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(
            Guid.Parse(TenantId), projectId, charged.GetProperty("id").GetGuid(), TestContext.Current.CancellationToken);
        Assert.Equal([new ProjectTaxedBase(19, 5000000m)], stored!.TaxedBases);
    }

    private static IEnumerable<decimal> Decimals(IEnumerable<JsonElement> items, string property) =>
        items.Select(item => item.GetProperty(property).GetDecimal());

    [Fact]
    public async Task ChangingTheStoredPricingDoesNotMoveTheFrozenAmounts()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var client = CreateBillingClient(factory);
        using var before = await SendAsync(client, HttpMethod.Get, BillingUrl(projectId));
        var original = await BodyAsync(before);

        // El precio guardado se mueve (sus hitos quedan vacíos): lo congelado al aprobar no.
        await ExecuteSqlAsync(
            factory,
            $"""
            UPDATE quotations.quotations
            SET project_plan_pricing = jsonb_set(project_plan_pricing, ARRAY['milestones'], '[]'::jsonb)
            WHERE id = '{setup.Quotation.Id}'
            """);

        using var after = await SendAsync(client, HttpMethod.Get, BillingUrl(projectId));
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal(original, await BodyAsync(after));
    }

    [Fact]
    public async Task AnExecutedQuotationShowsOnlyItsAdvance()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Executed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var client = CreateBillingClient(factory);

        using var response = await SendAsync(
            client, HttpMethod.Get, BillingUrl(projectId), evidenceFile: "projects_billing_executed_advance.json");

        var body = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("Executed", body.GetProperty("billingMode").GetString());
        Assert.Equal("USD", body.GetProperty("currency").GetString());
        var advance = Assert.Single(body.GetProperty("milestones").EnumerateArray());
        Assert.Equal(AdvanceMilestone, advance.GetProperty("id").GetGuid());
        Assert.Equal(20m, advance.GetProperty("percent").GetDecimal());
        Assert.Equal(2000000m, advance.GetProperty("base").GetDecimal());
        Assert.Equal(2000000m, advance.GetProperty("taxableBase").GetDecimal());
        Assert.Equal(0m, advance.GetProperty("exemptBase").GetDecimal());
        Assert.Equal(380000m, advance.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(2380000m, advance.GetProperty("total").GetDecimal());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("support").ValueKind);
        var totals = body.GetProperty("totals");
        Assert.Equal(JsonValueKind.Null, totals.GetProperty("agreed").ValueKind);
        Assert.Equal(2000000m, totals.GetProperty("pending").GetDecimal());
        AssertLastDayOfAMonth(body.GetProperty("nextCutOn"));
    }

    [Fact]
    public async Task TheCutDayOfTheQuotationMovesTheNextCut()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Executed, cutDay: 15);
        var projectId = await CreateProjectAsync(factory, setup);
        using var client = CreateBillingClient(factory);

        using var response = await SendAsync(client, HttpMethod.Get, BillingUrl(projectId));

        var body = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(15, body.GetProperty("cutDay").GetInt32());
        var next = DateOnly.Parse(body.GetProperty("nextCutOn").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        // El día de corte, tal como lo acordó la cotización, y nunca anterior a hoy.
        Assert.Equal(15, next.Day);
        Assert.True(next >= DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)));
    }

    [Fact]
    public async Task TheBoardRoutesStillCarryNoMoney()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        // Con el anticipo exigido (tarjeta 638): el tablero trae el aviso, pero sin dinero para quien no tiene projects.billing.manage. La
        // cotización congela además una tarifa trampa por rol (tarjeta 645): sólo sale por GET …/team y nunca por el tablero.
        using var setup = await SetUpApprovedWithBillingAsync(
            factory,
            ProjectBillingMode.Fixed,
            advanceRequired: true,
            rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", TrapRate)]);
        var projectId = await CreateProjectAsync(factory, setup);
        using var manager = CreateManager(factory);
        decimal[] amounts =
        [
            4000000m, 3000000m, 1000000m, 570000m, 4570000m, 5000000m, 950000m, 5950000m, 2000000m, 380000m, 2380000m, 500000m, 95000m,
            595000m, 12500000m, TrapMilestoneAmount, TrapRate,
        ];

        foreach (var url in new[] { ProjectsUrl(), $"{ProjectsUrl()}/{projectId}", $"{ProjectsUrl()}/{projectId}/quoted-scope" })
        {
            using var response = await SendAsync(manager, HttpMethod.Get, url);
            var body = await JsonOfAsync(response, HttpStatusCode.OK);
            AssertNoMoney(body, amounts, url);
        }

        // El aviso viene (el proyecto espera el anticipo) y su porcentaje y su monto no.
        using var board = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}");
        var hold = (await JsonOfAsync(board, HttpStatusCode.OK)).GetProperty("advanceHold");
        Assert.Equal(JsonValueKind.Object, hold.ValueKind);
        Assert.Equal(JsonValueKind.Null, hold.GetProperty("percent").ValueKind);
        Assert.Equal(JsonValueKind.Null, hold.GetProperty("amount").ValueKind);
        Assert.Equal(JsonValueKind.Null, hold.GetProperty("currency").ValueKind);
        Assert.False(hold.GetProperty("waivable").GetBoolean());
    }

    // Una tarifa por hora que nada más trae: si el tablero la copiara de la cotización, esta prueba la vería.
    private const decimal TrapRate = 8765432m;

    private static readonly string[] MoneyProperties = ["milestones", "totals", "currency"];

    // La moneda del anticipo (tarjeta 702) viaja sólo dentro de advanceHold y, sin projects.billing.manage, en null: en cualquier otro sitio
    // sigue prohibida.
    private static void AssertNoMoney(JsonElement element, decimal[] amounts, string where, bool insideHold = false)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var nullHoldCurrency = insideHold && property.Name == "currency" && property.Value.ValueKind == JsonValueKind.Null;
                    if (!nullHoldCurrency)
                    {
                        Assert.DoesNotContain(property.Name, MoneyProperties);
                    }

                    AssertNoMoney(property.Value, amounts, where, property.Name == "advanceHold");
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    AssertNoMoney(item, amounts, where, insideHold);
                }

                break;
            case JsonValueKind.Number:
                Assert.True(!amounts.Contains(element.GetDecimal()), $"{where} trae el monto {element.GetRawText()}.");
                break;
        }
    }

    [Fact]
    public async Task ABlankProjectIsExecutedWithoutMilestones()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        using var lead = CreateLeadClient(factory, members);
        var customerId = await CreateCustomerAsync(lead);
        using var manager = CreateManager(factory);
        using var created = await CreateBlankProjectAsync(
            manager, new { name = "Mantenimiento del portal", customerId, responsibleMemberId = members.Worker.MembershipId });
        var projectId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var client = CreateBillingClient(factory);

        using var response = await SendAsync(
            client, HttpMethod.Get, BillingUrl(projectId), evidenceFile: "projects_billing_blank.json");

        var body = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("Executed", body.GetProperty("billingMode").GetString());
        Assert.Equal("COP", body.GetProperty("currency").GetString());
        Assert.Equal(0, body.GetProperty("milestones").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("support").ValueKind);
        Assert.Equal(0, body.GetProperty("charges").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("totals").GetProperty("agreed").ValueKind);
        Assert.Equal(0m, body.GetProperty("totals").GetProperty("pending").GetDecimal());
        // Sin hitos que marcar, la raíz ofrece sólo lo del cobro por horas (tarjeta 650).
        Assert.Equal(
            ["EditBillingSettings", "ChooseBillingCompany", "CreateChargeDraft"],
            body.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));
        AssertLastDayOfAMonth(body.GetProperty("nextCutOn"));
    }

    // Tarjeta 739: cada cobro lleva su moneda, también cuando no es la del plan.
    [Fact]
    public async Task EveryChargeOfThePlanSaysItsOwnCurrency()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        await SeedChargeAsync(factory, projectId, 1, Modules.Projects.Domain.ProjectChargeStatus.Confirmed, "USD");
        await SeedChargeAsync(factory, projectId, 2, Modules.Projects.Domain.ProjectChargeStatus.Confirmed, "COP");
        using var client = CreateBillingClient(factory);

        using var response = await SendAsync(client, HttpMethod.Get, BillingUrl(projectId));

        var body = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("COP", body.GetProperty("currency").GetString());
        Assert.Equal(
            [(1L, "USD"), (2L, "COP")],
            body.GetProperty("charges").EnumerateArray()
                .Select(charge => (charge.GetProperty("number").GetInt64(), charge.GetProperty("currency").GetString()!))
                .OrderBy(charge => charge.Item1));
    }

    [Fact]
    public async Task AProjectOfAnotherTenantIs404InTheOwnRoute()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        await SeedTenantAsync(factory, OtherTenantId);
        using var owner = CreateBillingClient(factory);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        // El dueño lo lee: el proyecto existe. En su propia empresa, el de otra empresa no existe: 404, no 403 (el 403 es para la ruta ajena).
        using var own = await SendAsync(owner, HttpMethod.Get, BillingUrl(projectId));
        using var other = await SendAsync(outsider, HttpMethod.Get, BillingUrl(projectId, OtherTenantId));

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal("projects.project.not_found", (await ProblemOfAsync(other)).Code);
    }

    /// <summary>Lo cotizado por fase y tipo (tarjeta 676), leído por el lector del plan contra Postgres: una entrada por ítem, sin sumar, con la tasa
    /// del documento.</summary>
    [Fact]
    public async Task TheServiceValuesComeFromTheApprovedQuotation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        var developmentVariant = Guid.CreateVersion7();
        var mobileVariant = Guid.CreateVersion7();
        // En pesos: en otra moneda la cotización no discrimina IVA.
        await ApproveWithBillingAsync(
            factory, setup.Quotation.Id, ProjectBillingMode.Fixed, currency: "COP",
            serviceTypes:
            [
                new ProjectServiceTypeSnapshot(
                    DevelopmentServiceType, "Desarrollo", developmentVariant, developmentVariant, 19, ProductKind.Service, SalesUnit.Hour),
                new ProjectServiceTypeSnapshot(
                    MobileServiceType, "Móvil", mobileVariant, mobileVariant, 0, ProductKind.Service, SalesUnit.Service),
            ]);
        var projectId = await CreateProjectAsync(factory, setup);
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Guid.Parse(TenantId), projectId, TestContext.Current.CancellationToken);

        var values = await scope.ServiceProvider.GetRequiredService<ProjectBillingPlanReader>()
            .ListServiceValuesAsync(Guid.Parse(TenantId), project!, TestContext.Current.CancellationToken);

        var development = (DevelopmentServiceType, "Desarrollo", developmentVariant, true, 19, 1234567m);
        var mobile = (MobileServiceType, "Móvil", mobileVariant, true, 0, 1234567m);
        Assert.Equal(
            [
                ((Guid?)DiscoveryPhase, false, false, development),
                (DiscoveryPhase, false, false, development),
                (MobilePhase, true, false, mobile),
                (IntegrationsPhase, true, false, mobile),
                (null, false, false, development),
            ],
            values.Select(value => (
                value.PhaseId, value.InOptionalPhase, value.IsSupport,
                (value.ServiceTypeId, value.Name, value.VariantId, value.IsService, value.TaxPercentage, value.Value))));
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>()
            .ListServiceValuesAsync(Guid.Parse(OtherTenantId), setup.Quotation.Id, TestContext.Current.CancellationToken));
    }

    private static void AssertLastDayOfAMonth(JsonElement nextCutOn)
    {
        var date = DateOnly.Parse(nextCutOn.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(1, date.AddDays(1).Day);
    }
}
