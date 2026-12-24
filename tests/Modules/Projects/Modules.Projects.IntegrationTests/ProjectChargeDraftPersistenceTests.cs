using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>La persistencia del borrador de cobro por horas (spec 2026-12-23, tarjeta 650): columnas, el único borrador abierto por proyecto y la
/// carrera entre reclamar una hora y editarla. Va contra Postgres: la garantía es de la base.</summary>
public sealed class ProjectChargeDraftPersistenceTests
{
    private const string LastMigrationBeforeTheDrafts = "20261223041800_AddRoleRateCurrency";

    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenAsync()
    {
        var database = await StartDatabaseAsync();
        var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, TenantId);
        return (database, factory);
    }

    private static ProjectCharge Draft(Guid projectId, long number) =>
        ProjectCharge.StartDraft(
            Tenant, projectId, number, "Horas trabajadas", "COP", new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 20), null, Now);

    private static async Task SaveChargeAsync(QepApiFactory factory, ProjectCharge charge)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task ASecondOpenDraftOfTheProjectIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        await SaveChargeAsync(factory, Draft(project.Id, 1));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => SaveChargeAsync(factory, Draft(project.Id, 2)));

        Assert.Equal("projects.charge.draft_open", conflict.Code);
    }

    [Theory]
    [InlineData("Voided")]
    [InlineData("Confirmed")]
    [InlineData("Invoiced")]
    [InlineData("Paid")]
    public async Task AVoidedOrConfirmedChargeDoesNotBlockADraft(string status)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var earlier = Draft(project.Id, 1);
        await SaveChargeAsync(factory, earlier);
        await ProjectsQuotationSeed.ExecuteSqlAsync(factory, $"UPDATE projects.project_charges SET status = '{status}' WHERE id = '{earlier.Id}'");

        await SaveChargeAsync(factory, Draft(project.Id, 2));

        await using var scope = factory.Services.CreateAsyncScope();
        var charges = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().ListByProjectAsync(Tenant, project.Id, Ct);
        Assert.Equal(2, charges.Count);
    }

    // Quien lee el borrador cargó el proyecto antes de tomar el candado: entre una cosa y la otra puede nacer una historia con horas.
    [Fact]
    public async Task ADraftCanBeReadWithAStoryCreatedAfterTheProjectWasLoaded()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        // En blanco: un proyecto cotizado exigiría su plan de cobro congelado.
        var project = Project.CreateBlank(
            Tenant, "Mantenimiento", Walter, await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."), "Verde Esencial S.A.S.", Now);
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        var draft = Draft(project.Id, 1);
        await SaveChargeAsync(factory, draft);
        await using var scope = factory.Services.CreateAsyncScope();
        var stale = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().FindAsync(Tenant, project.Id, Ct);
        var story = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_stories (id, tenant_id, project_id, number, title, "column", out_of_scope, activity_count, created_at, updated_at)
            VALUES ('{story}', '{TenantId}', '{project.Id}', 99, 'Llegó tarde', 'ToDo', false, 0, now(), now())
            """);
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, source, charge_id, version, created_at, updated_at)
            VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{project.Id}', '{story}', '{Walter}', '2026-12-18', 60, 'Manual', '{draft.Id}', 1, now(), now())
            """);

        var charges = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().ListByProjectAsync(Tenant, project.Id, Ct);
        var view = await scope.ServiceProvider.GetRequiredService<ProjectChargeDraftReader>().ReadAsync(Tenant, stale!, draft, charges, Ct);

        Assert.Equal("Llegó tarde", Assert.Single(view.Draft.Unpriceable).Hour.StoryTitle);
    }

    [Fact]
    public async Task TheSettingsAndThePeriodSurviveTheRoundTrip()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var company = await SeedCompanyAsync(factory, Tenant);
        var draft = Draft(project.Id, 1);
        await SaveChargeAsync(factory, draft);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var settings = ProjectBillingSettings.Create(Tenant, project.Id, Now);
            settings.ChangeBilling(
                new ProjectBillingChange(18, company, new ProjectBillingAccount("Bancolombia", "123456", "COP"), false, false), 15, Today, Now);
            scope.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().Add(settings);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var stored = await read.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().FindAsync(Tenant, project.Id, Ct);
        var charge = await read.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, project.Id, draft.Id, Ct);

        Assert.NotNull(stored);
        Assert.Equal((18, new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 15)), (stored.CutDay, stored.CutDayChangedOn, stored.CutBeforeChange));
        Assert.Equal(new DateOnly(2026, 11, 15), stored.PreviousCutBeforeChange);
        Assert.Equal(company, stored.BillingCompanyId);
        Assert.Equal(new ProjectBillingAccount("Bancolombia", "123456", "COP"), stored.BillingAccount);
        Assert.NotNull(charge);
        Assert.Equal((new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 20)), (charge.PeriodFrom, charge.PeriodTo));
        Assert.Equal(ProjectChargeStatus.Draft, charge.Status);
    }

    [Fact]
    public async Task TheMigrationKeepsExistingSettingsAndCharges()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, TenantId);
        using var scope = factory.Services.CreateScope();
        var migrator = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().GetService<IMigrator>();
        await migrator.MigrateAsync(LastMigrationBeforeTheDrafts, Ct);
        var projectId = Guid.CreateVersion7();
        var chargeId = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.projects (id, tenant_id, name, status, customer_id, customer_name, responsible_member_id, last_story_number, version, created_at, updated_at)
            VALUES ('{projectId}', '{Tenant}', 'Portal', 'Active', '{Guid.CreateVersion7()}', 'Verde', '{Walter}', 0, 1, now(), now());
            INSERT INTO projects.project_billing_settings (project_id, tenant_id, version, created_at, updated_at)
            VALUES ('{projectId}', '{Tenant}', 3, now(), now());
            INSERT INTO projects.project_charges (id, tenant_id, project_id, number, kind, status, concept, currency, base, taxable_base, exempt_base, tax_amount, version, created_at, updated_at)
            VALUES ('{chargeId}', '{Tenant}', '{projectId}', 1, 'Support', 'Confirmed', 'Soporte', 'COP', 100, 100, 0, 19, 1, now(), now());
            """);

        await migrator.MigrateAsync(null, Ct);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT s.version::text || '|' || (s.cut_day IS NULL AND s.billing_company_id IS NULL)::text || '|' || c.status || '|' || c.base::text
                || '|' || c.tax_amount::text || '|' || (c.period_from IS NULL AND c.period_to IS NULL)::text
            FROM projects.project_billing_settings s JOIN projects.project_charges c ON c.project_id = s.project_id
            """,
            connection);
        Assert.Equal("3|true|Confirmed|100.00|19.00|true", (string?)await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task AnEditInFlightLosesAgainstTheClaim()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var draft = Draft(project.Id, 1);
        await SaveChargeAsync(factory, draft);
        var storyId = project.Stories[0].Id;
        var entry = project.LogTime(storyId, Walter, new TimeEntryValues(Today, 60, null), Today, Now);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var claiming = factory.Services.CreateAsyncScope();
        await using var editing = factory.Services.CreateAsyncScope();
        var claimed = await claiming.ServiceProvider.GetRequiredService<ITimeEntryRepository>().FindAsync(Tenant, storyId, entry.Id, Ct);
        var edited = await editing.ServiceProvider.GetRequiredService<ITimeEntryRepository>().FindAsync(Tenant, storyId, entry.Id, Ct);
        Assert.NotNull(claimed);
        Assert.NotNull(edited);

        project.ClaimTimeEntry(claimed, draft.Id, null, Now.AddHours(1));
        await claiming.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        project.EditTimeEntry(edited, new TimeEntryValues(Today, 30, null), Today, Now.AddHours(2), null);

        await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => editing.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct));
    }

    /// <summary>Tarjeta 650: el cuarto sitio de la regla del estado. Se compara con <see cref="TimeEntryBilling.StateOf"/> por cada estado.</summary>
    [Fact]
    public async Task OnlyUnbilledEntriesUpToTheDateCanBeClaimed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var other = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var through = new DateOnly(2026, 12, 20);

        async Task<TimeEntry> LogAsync(Project of, DateOnly date, bool billable = true)
        {
            var entry = of.LogTime(of.Stories[0].Id, Walter, new TimeEntryValues(date, 60, null), Today.AddDays(5), Now);
            if (!billable)
            {
                of.SetTimeEntryBillable(entry, false, null, Now);
            }

            await using var scope = factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
            return entry;
        }

        var expected = new List<Guid>();
        var free = await LogAsync(project, through);
        expected.Add(free.Id);
        var number = 0;
        foreach (var status in Enum.GetValues<ProjectChargeStatus>())
        {
            var chargeId = await SeedChargeAsync(factory, project.Id, ++number, status);
            var claimed = await LogAsync(project, through);
            await ClaimAsync(factory, claimed.Id, chargeId);
            if (TimeEntryBilling.StateOf(true, status) == TimeEntryState.Unbilled)
            {
                expected.Add(claimed.Id);
            }
        }

        await LogAsync(project, through, billable: false);
        await LogAsync(project, through.AddDays(1));
        await LogAsync(other, through);

        await using var read = factory.Services.CreateAsyncScope();
        var repository = read.ServiceProvider.GetRequiredService<ITimeEntryRepository>();
        var found = await repository.ListClaimableAsync(Tenant, project.Id, through, outOfScopeOnly: false, Ct);
        var foreign = await repository.ListClaimableAsync(Guid.Parse(OtherTenantId), project.Id, through, outOfScopeOnly: false, Ct);

        Assert.Equal(2, expected.Count);
        Assert.Equal(expected.Order(), found.Select(entry => entry.Id).Order());
        Assert.Empty(foreign);
    }

    // Tarjeta 668: con «sólo fuera del alcance» la misma consulta deja sólo las horas de las historias nuevas, con la misma regla del estado.
    [Fact]
    public async Task OnlyOutOfScopeHoursCanBeClaimedWhenAsked()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var through = Today;
        var outside = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_stories (id, tenant_id, project_id, number, title, "column", out_of_scope, activity_count, created_at, updated_at)
            VALUES ('{outside}', '{TenantId}', '{project.Id}', 99, 'Nueva', 'ToDo', true, 0, now(), now())
            """);

        async Task<Guid> LogAsync(Guid storyId, string date, bool billable = true, Guid? chargeId = null)
        {
            var id = Guid.CreateVersion7();
            await ProjectsQuotationSeed.ExecuteSqlAsync(
                factory,
                $"""
                INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, billable, source, version, created_at, updated_at)
                VALUES ('{id}', '{TenantId}', '{project.Id}', '{storyId}', '{Walter}', '{date}', 60, {billable}, 'Manual', 1, now(), now())
                """);
            if (chargeId is { } charge)
            {
                await ClaimAsync(factory, id, charge);
            }

            return id;
        }

        var draft = Draft(project.Id, 1);
        await SaveChargeAsync(factory, draft);
        var invoiced = await SeedChargeAsync(factory, project.Id, 2, ProjectChargeStatus.Invoiced);
        var voided = await SeedChargeAsync(factory, project.Id, 3, ProjectChargeStatus.Voided);
        var inside = await LogAsync(project.Stories[0].Id, "2026-12-18");
        var free = await LogAsync(outside, "2026-12-18");
        await LogAsync(outside, "2026-12-18", billable: false);
        await LogAsync(outside, "2026-12-18", chargeId: draft.Id);
        await LogAsync(outside, "2026-12-18", chargeId: invoiced);
        var ofVoided = await LogAsync(outside, "2026-12-18", chargeId: voided);
        await LogAsync(outside, "2026-12-21");

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>();
        var onlyOutside = await repository.ListClaimableAsync(Tenant, project.Id, through, outOfScopeOnly: true, Ct);
        var all = await repository.ListClaimableAsync(Tenant, project.Id, through, outOfScopeOnly: false, Ct);

        Assert.Equal(new[] { free, ofVoided }.Order(), onlyOutside.Select(entry => entry.Id).Order());
        Assert.Equal(new[] { inside, free, ofVoided }.Order(), all.Select(entry => entry.Id).Order());
    }

    [Fact]
    public async Task TheClaimedHoursAndTheOpenDraftAreFound()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var draft = Draft(project.Id, 1);
        await SaveChargeAsync(factory, draft);
        var confirmed = await SeedChargeAsync(factory, project.Id, 3, ProjectChargeStatus.Confirmed);
        var ids = new List<Guid>();
        foreach (var (minutes, chargeId) in new[] { (60, draft.Id), (90, confirmed), (90, confirmed) })
        {
            var entry = project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(Today, minutes, null), Today, Now);
            await using var scope = factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
            await ClaimAsync(factory, entry.Id, chargeId);
            ids.Add(entry.Id);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var entries = read.ServiceProvider.GetRequiredService<ITimeEntryRepository>();
        var charges = read.ServiceProvider.GetRequiredService<IProjectChargeRepository>();

        Assert.Equal([ids[0]], (await entries.ListByChargeAsync(Tenant, draft.Id, Ct)).Select(entry => entry.Id));
        Assert.Equal(draft.Id, (await charges.FindOpenDraftAsync(Tenant, project.Id, Ct))!.Id);
        Assert.Null(await charges.FindOpenDraftAsync(Guid.Parse(OtherTenantId), project.Id, Ct));
    }
}
