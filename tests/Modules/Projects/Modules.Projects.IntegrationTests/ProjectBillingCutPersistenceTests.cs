using System.Text.Json;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda y lee para el corte mensual (spec 2026-12-23, tarjeta 653): la marca de cada proyecto, la lista por páginas y
/// el borrador creado como sistema. Cada escritura va en su propio scope, como las corridas reales.</summary>
public sealed class ProjectBillingCutPersistenceTests
{
    private const string LastMigrationBeforeTheCuts = "20261223101556_AddProjectChargeConfirmation";

    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly DateTimeOffset RunAt = new(2027, 3, 1, 5, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenAsync()
    {
        var database = await StartDatabaseAsync();
        var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, TenantId);
        return (database, factory);
    }

    private static async Task<Project> SaveNewProjectAsync(QepApiFactory factory)
    {
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    private static async Task<bool> TryHandleAsync(QepApiFactory factory, Guid projectId, DateOnly cutOn)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IProjectBillingCutMarks>()
            .TryHandleAsync(Tenant, projectId, cutOn, RunAt, Ct);
    }

    private static async Task<string?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string?)await command.ExecuteScalarAsync(Ct);
    }

    private static Task<string?> MarkOfAsync(string connectionString, Guid projectId) =>
        ScalarAsync(
            connectionString,
            $"SELECT handled_through::text FROM projects.project_billing_cuts WHERE project_id = '{projectId}' AND tenant_id = '{TenantId}'");

    private static readonly DateOnly CutOn = new(2027, 2, 28);

    private static async Task<TimeEntry> LogAsync(QepApiFactory factory, Project project, DateOnly date, bool billable = true)
    {
        var today = new DateOnly(2027, 3, 1);
        var entry = project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(date, 60, null), today, RunAt);
        if (!billable)
        {
            project.SetTimeEntryBillable(entry, false, null, RunAt);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        return entry;
    }

    // Sin petición HTTP, como en el proceso: un scope propio, el proyecto recién cargado y el escritor de verdad.
    private static async Task<bool> CreateCutDraftAsync(QepApiFactory factory, Guid projectId, DateOnly cutOn)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().FindAsync(Tenant, projectId, Ct);
        Assert.NotNull(project);
        var due = new ProjectDueCut(projectId, project.Name, "COP", cutOn, new DateOnly(cutOn.Year, cutOn.Month, 1));
        return await scope.ServiceProvider.GetRequiredService<ProjectChargeWriter>()
            .CreateCutDraftAsync(Tenant, project, due, RunAt, Ct);
    }

    private static async Task<IReadOnlyList<ProjectCharge>> ChargesOfAsync(QepApiFactory factory, Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().ListByProjectAsync(Tenant, projectId, Ct);
    }

    private static Task<string?> CountAuditAndEventsAsync(string connectionString) =>
        ScalarAsync(
            connectionString,
            """
            SELECT (SELECT count(*) FROM audit.entries WHERE action = 'projects.charge.created')::text || '|'
                || (SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'projects.billing-cut.ready.v1')::text
            """);

    [Fact]
    public async Task ACutClaimsItsHoursWithItsAuditAndItsEvent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var onCutDay = await LogAsync(factory, project, CutOn);
        var nextDay = await LogAsync(factory, project, CutOn.AddDays(1));

        Assert.True(await CreateCutDraftAsync(factory, project.Id, CutOn));

        var charge = Assert.Single(await ChargesOfAsync(factory, project.Id));
        Assert.Equal((ProjectChargeKind.Executed, ProjectChargeStatus.Draft), (charge.Kind, charge.Status));
        Assert.Equal((new DateOnly(2027, 2, 1), CutOn), (charge.PeriodFrom!.Value, charge.PeriodTo!.Value));
        Assert.Equal("COP", charge.Currency);
        Assert.Null(charge.CreatedByMemberId);
        var connectionString = database.GetConnectionString();
        Task<string?> ClaimOfAsync(Guid entryId) =>
            ScalarAsync(
                connectionString,
                $"SELECT coalesce(charge_id::text, 'free') || '|' || version::text FROM projects.project_time_entries WHERE id = '{entryId}'");
        Assert.Equal($"{charge.Id}|2", await ClaimOfAsync(onCutDay.Id));
        Assert.Equal("free|1", await ClaimOfAsync(nextDay.Id));
        Assert.Equal(
            $"charge|{charge.Id}|{Guid.Empty}|System|success",
            await ScalarAsync(
                connectionString,
                "SELECT resource_type || '|' || resource_id || '|' || actor_id::text || '|' || actor_type || '|' || outcome FROM audit.entries WHERE action = 'projects.charge.created'"));
        Assert.Equal("1|1", await CountAuditAndEventsAsync(connectionString));
        Assert.Equal(
            charge.Id.ToString("D"),
            await ScalarAsync(connectionString, "SELECT correlation_id FROM platform.outbox_messages WHERE event_name = 'projects.billing-cut.ready.v1'"));
        using var document = JsonDocument.Parse((await ScalarAsync(
            connectionString, "SELECT payload::text FROM platform.outbox_messages WHERE event_name = 'projects.billing-cut.ready.v1'"))!);
        var payload = document.RootElement;
        Assert.Equal(
            ["chargeId", "cutOn", "occurredAt", "projectId", "projectName", "tenantId"],
            payload.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Tenant, payload.GetProperty("tenantId").GetGuid());
        Assert.Equal(project.Id, payload.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", payload.GetProperty("projectName").GetString());
        Assert.Equal(charge.Id, payload.GetProperty("chargeId").GetGuid());
        Assert.Equal("2027-02-28", payload.GetProperty("cutOn").GetString());
        Assert.Equal(RunAt, payload.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Equal("2027-02-28", await MarkOfAsync(connectionString, project.Id));
    }

    [Theory]
    [InlineData("no hours")]
    [InlineData("only non billable hours")]
    [InlineData("open draft")]
    public async Task ACutWithNothingToDraftIsHandledAndTheNumberReturns(string scenario)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var other = await SaveNewProjectAsync(factory);
        var january = new DateOnly(2027, 1, 31);
        if (scenario == "only non billable hours")
        {
            await LogAsync(factory, project, CutOn, billable: false);
        }
        else if (scenario == "open draft")
        {
            await LogAsync(factory, project, january);
            Assert.True(await CreateCutDraftAsync(factory, project.Id, january));
            await LogAsync(factory, project, CutOn);
        }

        var connectionString = database.GetConnectionString();
        var charges = await ChargesOfAsync(factory, project.Id);
        var published = await CountAuditAndEventsAsync(connectionString);

        Assert.False(await CreateCutDraftAsync(factory, project.Id, CutOn));

        Assert.Equal(charges.Select(charge => charge.Id), (await ChargesOfAsync(factory, project.Id)).Select(charge => charge.Id));
        Assert.Equal(published, await CountAuditAndEventsAsync(connectionString));
        Assert.Equal("2027-02-28", await MarkOfAsync(connectionString, project.Id));
        await LogAsync(factory, other, CutOn);
        Assert.True(await CreateCutDraftAsync(factory, other.Id, CutOn));
        Assert.Equal(charges.Count + 1, Assert.Single(await ChargesOfAsync(factory, other.Id)).Number);
    }

    [Fact]
    public async Task TheMarkOnlyMovesForward()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);

        Assert.True(await TryHandleAsync(factory, project.Id, new DateOnly(2027, 2, 28)));
        Assert.False(await TryHandleAsync(factory, project.Id, new DateOnly(2027, 2, 28)));
        Assert.False(await TryHandleAsync(factory, project.Id, new DateOnly(2027, 1, 31)));
        Assert.Equal("2027-02-28", await MarkOfAsync(database.GetConnectionString(), project.Id));

        Assert.True(await TryHandleAsync(factory, project.Id, new DateOnly(2027, 3, 31)));
        Assert.Equal("2027-03-31", await MarkOfAsync(database.GetConnectionString(), project.Id));
    }

    [Fact]
    public async Task TheFeedPagesEveryProjectOfTheTenantWithItsMark()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        var quoted = await SaveNewProjectAsync(factory);
        var blank = Project.CreateBlank(
            Tenant, "Mantenimiento", Walter, await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."), "Verde Esencial S.A.S.", RunAt);
        await ProjectPersistenceTests.SaveAsync(factory.Services, blank);
        var other = Guid.Parse(OtherTenantId);
        var foreign = ProjectPersistenceTests.NewProject(
            other, Guid.CreateVersion7(), await SeedCustomerAsync(factory, other, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, foreign);
        await TryHandleAsync(factory, blank.Id, new DateOnly(2027, 2, 28));
        await using var scope = factory.Services.CreateAsyncScope();
        var feed = scope.ServiceProvider.GetRequiredService<IProjectBillingCutFeed>();

        var one = Assert.Single(await feed.ListProjectsAsync(Tenant, null, 1, Ct));
        var two = Assert.Single(await feed.ListProjectsAsync(Tenant, one.Id, 1, Ct));

        Assert.Empty(await feed.ListProjectsAsync(Tenant, two.Id, 1, Ct));
        // El orden es el de la base (uuid byte a byte), que es el del texto hexadecimal del id.
        Assert.Equal(new[] { quoted.Id, blank.Id }.OrderBy(id => id.ToString(), StringComparer.Ordinal), [one.Id, two.Id]);
        var rows = new[] { one, two };
        var blankRow = Assert.Single(rows, row => row.Id == blank.Id);
        Assert.Equal(("Mantenimiento", null, RunAt, new DateOnly(2027, 2, 28)),
            (blankRow.Name, blankRow.QuotationId, blankRow.CreatedAt, blankRow.HandledThrough));
        var quotedRow = Assert.Single(rows, row => row.Id == quoted.Id);
        Assert.Equal(quoted.QuotationId, quotedRow.QuotationId);
        Assert.Null(quotedRow.HandledThrough);
        Assert.Equal(new[] { Tenant, other }.OrderBy(id => id.ToString(), StringComparer.Ordinal), await feed.ListTenantIdsAsync(Ct));
    }

    [Fact]
    public async Task TheMigrationStartsExistingProjectsAtTheirNextCut()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, TenantId);
        using var scope = factory.Services.CreateScope();
        var migrator = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().GetService<IMigrator>();
        await migrator.MigrateAsync(LastMigrationBeforeTheCuts, Ct);
        var projectId = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.projects (id, tenant_id, name, status, customer_id, customer_name, responsible_member_id, last_story_number, version, created_at, updated_at)
            VALUES ('{projectId}', '{Tenant}', 'Portal', 'Active', '{Guid.CreateVersion7()}', 'Verde', '{Walter}', 0, 1, now(), now())
            """);
        var connectionString = database.GetConnectionString();
        const string TwoDaysAgo = "SELECT ((now() AT TIME ZONE 'UTC')::date - 2)::text";
        var before = await ScalarAsync(connectionString, TwoDaysAgo);

        await migrator.MigrateAsync(null, Ct);

        var mark = await MarkOfAsync(connectionString, projectId);
        // La fecha UTC puede cambiar entre una lectura y otra: vale la de antes o la de después de migrar.
        Assert.Contains(mark, new[] { before, await ScalarAsync(connectionString, TwoDaysAgo) });
    }
}
