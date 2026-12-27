using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Qep.Testing;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// Spec 2026-12-15, tarea 3.4 (CA-5): el purgador de Proyectos deja sin filas lo de la empresa que se elimina y no toca nada de la otra.
/// Cada empresa tiene dos roles, un tipo de servicio (sobre un servicio del catálogo) y una plantilla, sembrados por la API.
/// </summary>
public sealed class ProjectsTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SeedProjectsDataAsync(QepApiFactory factory, string subjectId, string tenantId)
    {
        using var client = CreateClient(
            factory, subjectId, tenantId,
            ProjectsPermissions.Read, ProjectsPermissions.Manage, "catalog.product.read", "catalog.product.manage");
        var developer = Guid.CreateVersion7();
        using var roles = await SendAsync(client, HttpMethod.Put, $"{ProjectsUrl(tenantId)}/roles", new
        {
            roles = new[]
            {
                new { id = developer, name = "Desarrollador", hourlyRate = 120_000m, archived = false },
                new { id = Guid.CreateVersion7(), name = "Diseñador", hourlyRate = 90_000m, archived = false },
            },
        });
        Assert.Equal(HttpStatusCode.OK, roles.StatusCode);
        var service = await CreateCatalogProductAsync(client, "Desarrollo a la medida", "SRV-DEV", "Service", tenantId: tenantId);
        using var type = await SendAsync(
            client, HttpMethod.Post, $"{ProjectsUrl(tenantId)}/service-types",
            new { name = "Desarrollo", variantId = service.Variants[0].Id, isDefault = false });
        Assert.Equal(HttpStatusCode.Created, type.StatusCode);
        using var template = await SendAsync(client, HttpMethod.Post, $"{ProjectsUrl(tenantId)}/scope-templates", new
        {
            name = "Tienda en línea",
            content = new
            {
                phases = new object[]
                {
                    new
                    {
                        name = "Descubrimiento",
                        optional = false,
                        items = new object[] { new { text = "Talleres", detail = (string?)null, estimates = new object[] { new { roleId = developer, hours = 8m } } } },
                    },
                },
                items = Array.Empty<object>(),
                assumptions = "",
                exclusions = "",
            },
        });
        Assert.Equal(HttpStatusCode.Created, template.StatusCode);
        // Un proyecto con sus épicas e historias, por el repositorio: la cotización de origen es una referencia blanda.
        var project = ProjectPersistenceTests.NewProject(
            Guid.Parse(tenantId), Guid.CreateVersion7(), await SeedCustomerAsync(factory, Guid.Parse(tenantId), "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        // Una historia con un criterio y una fila de movimiento: las dos tablas nuevas de la rebanada 2 llegan con filas.
        using var scope = factory.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().FindAsync(Guid.Parse(tenantId), project.Id, Ct);
        Assert.NotNull(saved);
        var actor = Guid.CreateVersion7();
        var storyId = saved.Stories[0].Id;
        saved.EditStory(
            storyId, null,
            new StoryEdit(saved.Stories[0].Title, null, null, null, null, [new AcceptanceCriterionInput(null, "Acta firmada", false)]),
            actor, DateTimeOffset.UtcNow);
        saved.MoveStory(storyId, StoryColumn.InProgress, false, actor, DateTimeOffset.UtcNow);
        // Una dependencia entre dos historias (tarjeta 786): la tabla nueva también llega con filas.
        saved.SetStoryDependencies(saved.Stories[1].Id, [storyId], actor, DateTimeOffset.UtcNow);
        // Un registro de tiempo y un cronómetro: las dos tablas de la rebanada 7 llegan con filas.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var timers = scope.ServiceProvider.GetRequiredService<IStoryTimerRepository>();
        var billedEntry = saved.LogTime(storyId, actor, new TimeEntryValues(today, 30, "Taller"), today, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(billedEntry);
        timers.Add(saved.StartTimer(storyId, actor, DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        // Un cobro con su número: las dos tablas de los cobros (tarjeta 633) llegan con filas.
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var number = await scope.ServiceProvider.GetRequiredService<IProjectChargeNumberGenerator>().NextAsync(Guid.Parse(tenantId), Ct);
        var charge = ProjectCharge.Mark(
            Guid.Parse(tenantId), project.Id, number, ProjectChargeKind.Milestone, "Anticipo", "USD",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        // Con su prefactura y su número: las dos tablas de las prefacturas (tarjeta 658) llegan con filas.
        var preInvoiceNumber = await scope.ServiceProvider.GetRequiredService<IProjectPreInvoiceNumberGenerator>()
            .NextAsync(Guid.Parse(tenantId), Ct);
        var payee = new ProjectBillingPayee(null, new ProjectBillingAccount("Bancolombia", "100", "COP"));
        var preInvoice = charge.GeneratePreInvoice(preInvoiceNumber, payee, true, DateTimeOffset.UtcNow);
        // Enviada, con su enlace (tarjeta 659): la tabla de enlaces también llega con filas.
        var sendId = Guid.CreateVersion7();
        charge.SendPreInvoice(sendId, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IProjectPreInvoiceLinkRepository>().Add(ProjectPreInvoiceLink.Issue(
            sendId, Guid.Parse(tenantId), preInvoice.Id, PublicLinkTokens.HashOf(sendId.ToString()), DateTimeOffset.UtcNow));
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        // Una orden de compra del cliente (tarjeta 664): la tabla nueva también llega con filas.
        scope.ServiceProvider.GetRequiredService<IClientPurchaseOrderRepository>().Add(ClientPurchaseOrder.Create(
            Guid.Parse(tenantId), project.Id,
            new ClientPurchaseOrderData("OC-1", today, 1_000m, "USD", null, Guid.CreateVersion7(), "oc.pdf", []), DateTimeOffset.UtcNow));
        // Una exigencia del anticipo quitada (tarjeta 638): la tabla nueva también llega con filas.
        scope.ServiceProvider.GetRequiredService<IProjectAdvanceWaiverRepository>().Add(
            ProjectAdvanceWaiver.Create(Guid.Parse(tenantId), project.Id, "El cliente paga contra la primera entrega", DateTimeOffset.UtcNow));
        // El nivel ya avisado del consumo de horas (tarjeta 790): la tabla nueva también llega con filas.
        var hoursNotice = ProjectHoursNotice.Start(Guid.Parse(tenantId), project.Id, DateTimeOffset.UtcNow);
        hoursNotice.Observe(HoursStatus.AtRisk, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IProjectHoursNoticeRepository>().Add(hoursNotice);
        // El hito de una fase opcional agregada (tarjeta 670): la tabla nueva también llega con filas.
        scope.ServiceProvider.GetRequiredService<IProjectAddedMilestoneRepository>().Add(ProjectAddedMilestone.Create(
            Guid.Parse(tenantId), project.Id, Guid.CreateVersion7(), "Integraciones", OptionalPhasePaymentPlan.FixedAmount,
            new ProjectChargeAmounts(10m, 10m, 0m, 1.9m), DateTimeOffset.UtcNow));
        // Un costo por hora de un rol (tarjeta 672): la tabla nueva también llega con filas.
        scope.ServiceProvider.GetRequiredService<IProjectRoleCostRepository>().Add(ProjectRoleCost.Create(
            Guid.Parse(tenantId), developer, "COP", today, 1_000m, DateTimeOffset.UtcNow));
        // Los ajustes de cobro con su equipo (tarjeta 645): las dos tablas nuevas también llegan con filas.
        var settings = ProjectBillingSettings.Create(Guid.Parse(tenantId), project.Id, DateTimeOffset.UtcNow);
        settings.ReplaceTeam([new ProjectTeamAssignment(actor, developer)], DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().Add(settings);
        // Un corte atendido (tarjeta 653): la tabla de marcas también llega con filas.
        Assert.True(await scope.ServiceProvider.GetRequiredService<IProjectBillingCutMarks>()
            .TryHandleAsync(Guid.Parse(tenantId), project.Id, today, DateTimeOffset.UtcNow, Ct));
        // Un cobro por horas confirmado (tarjeta 651): la tabla de líneas también llega con filas.
        var (confirmed, lines) = ConfirmedCharge(
            Guid.Parse(tenantId), project.Id, number + 1000, actor, await SeedCompanyAsync(factory, Guid.Parse(tenantId)), (storyId, 100m));
        var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        charges.Add(confirmed);
        charges.AddLines(lines);
        // Un paso de estado (tarjeta 804): la tabla nueva también llega con filas.
        saved.Cancel("El cliente no sigue", actor, DateTimeOffset.UtcNow);
        await unitOfWork.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        // Un cierre ya avisado de soporte (tarjeta 806): la tabla nueva también llega con filas.
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            "INSERT INTO projects.project_support_notices (closing_id, tenant_id, project_id, notified_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{tenantId}', '{project.Id}', now())");
        // La ventana del aviso de un cierre (tarjeta 848): la tabla nueva también llega con filas.
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            "INSERT INTO projects.project_support_notice_windows (closing_id, tenant_id, project_id, notify_from, notify_until, recorded_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{tenantId}', '{project.Id}', '2027-01-18', '2027-01-25', now())");
        // Horas cobradas (tarjeta 647): el registro lo reclama el cobro. El purgador borra los cobros antes que los registros, y la FK SET NULL deja
        // que ese orden pase; con una FK sin acción la purga de una empresa con horas cobradas fallaría.
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory, $"UPDATE projects.project_time_entries SET charge_id = '{charge.Id}' WHERE id = '{billedEntry.Id}'");
    }

    [Fact]
    public async Task ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedProjectsDataAsync(factory, SubjectId, ProjectsApiHarness.TenantId);
        await SeedProjectsDataAsync(factory, OtherSubjectId, OtherTenantId);
        var connectionString = database.GetConnectionString();
        var tenant = Guid.Parse(ProjectsApiHarness.TenantId);
        var witness = Guid.Parse(OtherTenantId);
        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(candidate => candidate.Source == "projects");
        Assert.Equal(
            ["projects.client_purchase_orders", "projects.project_added_milestones", "projects.project_advance_waivers", "projects.project_billing_cuts", "projects.project_billing_settings", "projects.project_charge_lines", "projects.project_charge_number_counters", "projects.project_charges", "projects.project_epics", "projects.project_hours_notices", "projects.project_pre_invoice_links", "projects.project_pre_invoice_number_counters", "projects.project_pre_invoices", "projects.project_status_changes", "projects.project_stories", "projects.project_story_activities", "projects.project_story_criteria", "projects.project_story_dependencies", "projects.project_story_timers", "projects.project_support_notices", "projects.project_support_notice_windows", "projects.project_team_members", "projects.project_time_entries", "projects.projects", "projects.role_costs", "projects.roles", "projects.scope_templates", "projects.service_types"],
            purger.Tables.Select(table => $"{table.Schema}.{table.Table}").Order());
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));

        var purged = await purger.PurgeAsync(tenant, Ct);

        Assert.Equal(before.Values.Sum(), purged);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant), row => Assert.Equal(0L, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness));
    }
}
