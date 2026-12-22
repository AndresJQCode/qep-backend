using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;
using QuotationBillingMode = Modules.Quotations.Domain.ProjectBillingMode;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda y lee para el cobro automático de los hitos por fecha (spec 2026-12-22, tarjeta 640, pasos 2 y 3): la lista
/// de proyectos por páginas, los hitos ya tocados y el alta como sistema. Cada escritura va en su propio scope, como las corridas reales.</summary>
public sealed class ProjectDueMilestonePersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Other = Guid.Parse(OtherTenantId);
    private static readonly Guid Milestone1 = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Milestone2 = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly ProjectChargeAmounts Amounts = new(4000000m, 3000000m, 1000000m, 570000m);

    private static async Task<Project> SaveProjectAsync(QepApiFactory factory, Guid tenant, string name = "Portal de pacientes")
    {
        var project = ProjectPersistenceTests.NewProject(
            tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, tenant, "Verde Esencial S.A.S."), name);
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    private static async Task SaveChargesAsync(QepApiFactory factory, params ProjectCharge[] charges)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        foreach (var charge in charges)
        {
            repository.Add(charge);
        }

        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheFeedPagesOnlyProjectsFromAQuotationOfThatTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var first = await SaveProjectAsync(factory, Tenant);
        var second = await SaveProjectAsync(factory, Tenant);
        var third = await SaveProjectAsync(factory, Tenant);
        var foreign = await SaveProjectAsync(factory, Other);
        var blankId = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        // El orden de la lista es el de la base (uuid byte a byte), que es el del texto hexadecimal del id, no el de Guid.CompareTo de .NET.
        var expected = new[] { first.Id, second.Id, third.Id }.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList();
        await using var scope = factory.Services.CreateAsyncScope();
        var feed = scope.ServiceProvider.GetRequiredService<IProjectDueMilestoneFeed>();
        var ct = TestContext.Current.CancellationToken;

        var one = Assert.Single(await feed.ListProjectsAsync(Tenant, null, 1, ct));
        var two = Assert.Single(await feed.ListProjectsAsync(Tenant, one.Id, 1, ct));
        var three = Assert.Single(await feed.ListProjectsAsync(Tenant, two.Id, 1, ct));

        Assert.Equal(expected, [one.Id, two.Id, three.Id]);
        Assert.Empty(await feed.ListProjectsAsync(Tenant, three.Id, 1, ct));
        var everything = await feed.ListProjectsAsync(Tenant, null, 10, ct);
        Assert.Equal(3, everything.Count);
        var firstRow = Assert.Single(everything, row => row.Id == first.Id);
        Assert.Equal(first.QuotationId, firstRow.QuotationId);
        Assert.Equal("Portal de pacientes", firstRow.Name);
        Assert.DoesNotContain(everything, row => row.Id == blankId || row.Id == foreign.Id);
        Assert.Equal(new[] { Tenant, Other }.OrderBy(id => id.ToString(), StringComparer.Ordinal), await feed.ListTenantIdsAsync(ct));
    }

    [Fact]
    public async Task TouchedMilestonesIncludeEveryStatusButNotTheSupport()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var projectA = await SaveProjectAsync(factory, Tenant);
        var projectB = await SaveProjectAsync(factory, Tenant);
        var untouched = await SaveProjectAsync(factory, Tenant);
        var now = new DateTimeOffset(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);
        await SaveChargesAsync(
            factory,
            ProjectCharge.Mark(Tenant, projectA.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "USD", Amounts, Milestone1, null, now),
            ProjectCharge.BornVoided(Tenant, projectA.Id, 2, "Entrega", "USD", Amounts, Milestone2, null, "No se cobra", now),
            // El soporte no tiene hito: no es un par proyecto-hito.
            ProjectCharge.Mark(Tenant, projectA.Id, 3, ProjectChargeKind.Support, "Soporte", "USD", Amounts, null, null, now),
            ProjectCharge.Mark(Tenant, projectB.Id, 4, ProjectChargeKind.Milestone, "Anticipo", "USD", Amounts, Milestone1, null, now));
        await using var scope = factory.Services.CreateAsyncScope();
        var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();

        var touched = await charges.ListTouchedMilestonesAsync(
            Tenant, [projectA.Id, projectB.Id, untouched.Id], TestContext.Current.CancellationToken);

        Assert.Equal(
            new[] { (projectA.Id, Milestone1), (projectA.Id, Milestone2), (projectB.Id, Milestone1) }.Order(),
            touched.Select(row => (row.ProjectId, row.MilestoneId)).Order());
        Assert.Empty(await charges.ListTouchedMilestonesAsync(Tenant, [untouched.Id], TestContext.Current.CancellationToken));
        Assert.Empty(await charges.ListTouchedMilestonesAsync(Other, [projectA.Id], TestContext.Current.CancellationToken));
    }

    private static readonly DateTimeOffset RunAt = new(2027, 3, 31, 15, 0, 0, TimeSpan.Zero);

    /// <summary>El hito «Cierre» (por fecha, 2027-03-31) del plan que la cotización congeló, tal como lo entrega el lector: lo que se cobra sale
    /// del plan de verdad, no de valores armados a mano.</summary>
    private static async Task<ProjectDueMilestone> DueClosingAsync(QepApiFactory factory, Setup setup, Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var plan = await scope.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>()
            .FindAsync(Tenant, setup.Quotation.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(plan);
        var milestone = Assert.Single(plan.Milestones, candidate => candidate.Id == ClosingMilestone);
        return new ProjectDueMilestone(projectId, "Portal de pacientes", ProjectChargeTarget.OfMilestone(plan, milestone), milestone.Date!.Value);
    }

    private static async Task<bool> ChargeDueAsync(QepApiFactory factory, ProjectDueMilestone due, DateTimeOffset now)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ProjectChargeWriter>()
            .ChargeDueMilestoneAsync(Tenant, due, now, TestContext.Current.CancellationToken);
    }

    private static async Task<IReadOnlyList<ProjectCharge>> ChargesOfAsync(QepApiFactory factory, Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .ListByProjectAsync(Tenant, projectId, TestContext.Current.CancellationToken);
    }

    private static async Task<List<object?[]>> RowsAsync(QepApiFactory factory, string sql, params (string Name, object Value)[] parameters)
    {
        var connectionString = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var values = new object?[reader.FieldCount];
            reader.GetValues(values!);
            rows.Add(values.Select(value => value is DBNull ? null : value).ToArray());
        }

        return rows;
    }

    private static Task<List<object?[]>> DueEventsAsync(QepApiFactory factory) =>
        RowsAsync(
            factory,
            "SELECT payload::text, correlation_id FROM platform.outbox_messages WHERE event_name = 'projects.milestone.due.v1'");

    private static Task<List<object?[]>> SystemAuditAsync(QepApiFactory factory) =>
        RowsAsync(
            factory,
            "SELECT action, resource_type, resource_id, actor_id, actor_type, outcome FROM audit.entries WHERE actor_type = 'System'");

    [Fact]
    public async Task ADueMilestoneIsChargedWithItsAuditAndItsEvent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        var due = await DueClosingAsync(factory, setup, projectId);

        Assert.True(await ChargeDueAsync(factory, due, RunAt));

        var charge = Assert.Single(await ChargesOfAsync(factory, projectId));
        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
        Assert.Equal(ProjectChargeKind.Milestone, charge.Kind);
        Assert.Equal(1, charge.Number);
        Assert.Equal("Cierre", charge.Concept);
        Assert.Equal("USD", charge.Currency);
        Assert.Equal(1000000m, charge.Base);
        Assert.Equal(ClosingMilestone, charge.MilestoneId);
        Assert.Null(charge.CreatedByMemberId);
        Assert.Equal(RunAt, charge.CreatedAt);
        var audit = Assert.Single(await SystemAuditAsync(factory));
        Assert.Equal("projects.charge.created", audit[0]);
        Assert.Equal("charge", audit[1]);
        Assert.Equal(charge.Id.ToString(), audit[2]);
        Assert.Equal(Guid.Empty, audit[3]);
        Assert.Equal("System", audit[4]);
        Assert.Equal("success", audit[5]);
        var message = Assert.Single(await DueEventsAsync(factory));
        Assert.Equal(charge.Id.ToString("D"), message[1]);
        using var document = JsonDocument.Parse((string)message[0]!);
        var payload = document.RootElement;
        Assert.Equal(
            ["chargeId", "dueOn", "milestoneId", "milestoneName", "occurredAt", "projectId", "projectName", "tenantId"],
            payload.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Tenant, payload.GetProperty("tenantId").GetGuid());
        Assert.Equal(projectId, payload.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", payload.GetProperty("projectName").GetString());
        Assert.Equal(ClosingMilestone, payload.GetProperty("milestoneId").GetGuid());
        Assert.Equal("Cierre", payload.GetProperty("milestoneName").GetString());
        Assert.Equal(charge.Id, payload.GetProperty("chargeId").GetGuid());
        Assert.Equal("2027-03-31", payload.GetProperty("dueOn").GetString());
        Assert.Equal(RunAt, payload.GetProperty("occurredAt").GetDateTimeOffset());
    }

    public static TheoryData<string> PriorCharges => new() { "Confirmed", "Voided" };

    [Theory]
    [MemberData(nameof(PriorCharges))]
    public async Task AMilestoneWithAChargeIsLeftAloneAndTheNumberReturns(string prior)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, QuotationBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        if (prior == "Confirmed")
        {
            await ChargeAsync(biller, projectId, ClosingMilestone);
        }
        else
        {
            using var voided = await SendAsync(
                biller, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/milestones/{ClosingMilestone}/void", Reason);
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        }

        var before = await ChargesOfAsync(factory, projectId);
        var due = await DueClosingAsync(factory, setup, projectId);

        Assert.False(await ChargeDueAsync(factory, due, RunAt));

        Assert.Equal(before.Select(charge => charge.Id), (await ChargesOfAsync(factory, projectId)).Select(charge => charge.Id));
        Assert.Empty(await SystemAuditAsync(factory));
        Assert.Empty(await DueEventsAsync(factory));
        // El número que la corrida tomó volvió con la transacción: el siguiente cobro de la empresa es el 2, sin hueco.
        var next = await ChargeAsync(biller, projectId, DiscoveryDeliveryMilestone);
        Assert.Equal(2, next.GetProperty("number").GetInt64());
    }
}
