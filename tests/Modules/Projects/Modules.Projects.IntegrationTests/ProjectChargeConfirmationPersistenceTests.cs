using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>La persistencia de editar y confirmar el borrador de cobro por horas (spec 2026-12-23, tarjeta 651): lo desmarcado, lo congelado, las
/// líneas, lo cobrado por historia y las carreras con una hora en vuelo. Va contra Postgres: la garantía es de la base.</summary>
public sealed class ProjectChargeConfirmationPersistenceTests
{
    private const string LastMigrationBeforeTheConfirmation = "20261223074412_AddProjectChargeDrafts";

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

    private static async Task<Project> SaveNewProjectAsync(QepApiFactory factory)
    {
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    private static ProjectCharge Draft(Guid projectId, long number) =>
        ProjectCharge.StartDraft(
            Tenant, projectId, number, "Horas trabajadas", "COP", new DateOnly(2026, 12, 16), Today, null, Now);

    private static async Task SaveChargeAsync(QepApiFactory factory, ProjectCharge charge, IReadOnlyList<ProjectChargeLine>? lines = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        charges.Add(charge);
        charges.AddLines(lines ?? []);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static async Task<ProjectCharge> FindAsync(QepApiFactory factory, Guid projectId, Guid chargeId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, projectId, chargeId, Ct))!;
    }

    private static async Task<TimeEntry> SaveEntryAsync(QepApiFactory factory, Project project)
    {
        var entry = project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(Today, 60, null), Today, Now);
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        return entry;
    }

    [Fact]
    public async Task TheFrozenChargeSurvivesTheRoundTrip()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var draft = Draft(project.Id, 1);
        draft.ExcludeEntries([Guid.CreateVersion7()], Now);
        await SaveChargeAsync(factory, draft);
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var company = await SeedCompanyAsync(factory, Tenant);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var tracked = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, project.Id, draft.Id, Ct);
            Assert.Single(tracked!.ExcludedEntryIds);
            Assert.True(tracked.ExcludeEntries([first, second], Now.AddMinutes(1)));
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        Assert.Equal([first, second], (await FindAsync(factory, project.Id, draft.Id)).ExcludedEntryIds);

        ProjectChargeLine expected;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
            var tracked = await charges.FindAsync(Tenant, project.Id, draft.Id, Ct);
            var line = FrozenLine(project.Stories[0].Id, Walter, 142_500.50m);
            var phase = new ChargeDraftPhase(null, "Sin fase", 1_000_000m, 50_000m, 142_500.50m, 19.25m, false);
            var lines = tracked!.Confirm(
                new ProjectChargeDraft(
                    [line], [], [phase], [], new ProjectChargeAmounts(142_500.50m, 142_500.50m, 0m, 27_075.10m), 0m),
                new ProjectChargeIssuer(company, "QCode S.A.S.", true),
                advanceChargeId: null,
                Now.AddHours(1));
            charges.AddLines(lines);
            expected = Assert.Single(lines);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        var stored = await FindAsync(factory, project.Id, draft.Id);
        Assert.Equal(ProjectChargeStatus.Confirmed, stored.Status);
        Assert.Empty(stored.ExcludedEntryIds);
        Assert.Equal((142_500.50m, 27_075.10m), (stored.Base, stored.TaxAmount));
        Assert.Equal(
            (company, "QCode S.A.S.", true),
            (stored.BillingCompanyId!.Value, stored.BillingCompanyName, stored.BillingChargesVat!.Value));
        Assert.Equal(
            [new ChargeDraftPhase(null, "Sin fase", 1_000_000m, 50_000m, 142_500.50m, 19.25m, false)], stored.Phases!);

        await using var read = factory.Services.CreateAsyncScope();
        var repository = read.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var found = Assert.Single(await repository.ListLinesAsync(Tenant, draft.Id, Ct));
        Assert.Equal(expected.ToDraftLine(), found.ToDraftLine());
        Assert.Empty(await repository.ListLinesAsync(Guid.Parse(OtherTenantId), draft.Id, Ct));
    }

    [Fact]
    public async Task TheMigrationKeepsExistingChargesAndHours()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, TenantId);
        using var scope = factory.Services.CreateScope();
        var migrator = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().GetService<IMigrator>();
        await migrator.MigrateAsync(LastMigrationBeforeTheConfirmation, Ct);
        var projectId = Guid.CreateVersion7();
        var storyId = Guid.CreateVersion7();
        var chargeId = Guid.CreateVersion7();
        var entryId = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.projects (id, tenant_id, name, status, customer_id, customer_name, responsible_member_id, last_story_number, version, created_at, updated_at)
            VALUES ('{projectId}', '{Tenant}', 'Portal', 'Active', '{Guid.CreateVersion7()}', 'Verde', '{Walter}', 1, 1, now(), now());
            INSERT INTO projects.project_stories (id, tenant_id, project_id, number, title, "column", out_of_scope, activity_count, created_at, updated_at)
            VALUES ('{storyId}', '{Tenant}', '{projectId}', 1, 'Talleres', 'ToDo', false, 0, now(), now());
            INSERT INTO projects.project_charges (id, tenant_id, project_id, number, kind, status, concept, currency, base, taxable_base, exempt_base, tax_amount, period_from, period_to, version, created_at, updated_at)
            VALUES ('{chargeId}', '{Tenant}', '{projectId}', 1, 'Executed', 'Draft', 'Horas', 'COP', 0, 0, 0, 0, '2026-12-16', '2026-12-20', 1, now(), now());
            INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, source, charge_id, version, created_at, updated_at)
            VALUES ('{entryId}', '{Tenant}', '{projectId}', '{storyId}', '{Walter}', '2026-12-18', 60, 'Manual', '{chargeId}', 4, now(), now())
            """);

        await migrator.MigrateAsync(null, Ct);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.status || '|' || c.excluded_entry_ids::text || '|'
                || (c.billing_company_id IS NULL AND c.billing_company_name IS NULL AND c.billing_charges_vat IS NULL AND c.phases IS NULL)::text
                || '|' || (e.charge_id = c.id)::text || '|' || e.version::text
            FROM projects.project_charges c JOIN projects.project_time_entries e ON e.project_id = c.project_id
            """,
            connection);
        Assert.Equal("Draft|{}|true|true|4", (string?)await command.ExecuteScalarAsync(Ct));
        var stored = await FindAsync(factory, projectId, chargeId);
        Assert.Empty(stored.ExcludedEntryIds);
        Assert.Null(stored.Phases);
    }

    [Fact]
    public async Task DeletingADraftLeavesItsReleasedHours()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var draft = Draft(project.Id, 1);
        await SaveChargeAsync(factory, draft);
        var entry = await SaveEntryAsync(factory, project);
        await ClaimAsync(factory, entry.Id, draft.Id);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
            var tracked = await charges.FindAsync(Tenant, project.Id, draft.Id, Ct);
            var claimed = Assert.Single(
                await scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().ListByChargeForUpdateAsync(Tenant, draft.Id, Ct));
            project.ReleaseTimeEntry(claimed, draft.Id, Now.AddHours(1));
            charges.Remove(tracked!);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var read = factory.Services.CreateAsyncScope();
        Assert.Null(await read.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, project.Id, draft.Id, Ct));
        var stored = await read.ServiceProvider.GetRequiredService<ITimeEntryRepository>().FindAsync(Tenant, entry.StoryId, entry.Id, Ct);
        Assert.NotNull(stored);
        Assert.Equal((null, 2L), (stored.ChargeId, stored.Version));
    }

    [Fact]
    public async Task BilledIsTheSumOfTheLinesOfLiveCharges()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var other = await SaveNewProjectAsync(factory);
        var story = project.Stories[0].Id;
        var secondStory = Guid.CreateVersion7();
        var number = 0;
        var company = await SeedCompanyAsync(factory, Tenant);

        async Task ChargeAsync(Project of, ProjectChargeStatus status, params (Guid StoryId, decimal Value)[] lines)
        {
            var (charge, frozen) = ConfirmedCharge(Tenant, of.Id, ++number, Walter, company, lines);
            await SaveChargeAsync(factory, charge, frozen);
            await ProjectsQuotationSeed.ExecuteSqlAsync(factory, $"UPDATE projects.project_charges SET status = '{status}' WHERE id = '{charge.Id}'");
        }

        // Un valor distinto por estado: la suma dice exactamente cuáles entraron.
        await ChargeAsync(project, ProjectChargeStatus.Draft, (story, 1m));
        await ChargeAsync(project, ProjectChargeStatus.Confirmed, (story, 10m), (secondStory, 5m));
        await ChargeAsync(project, ProjectChargeStatus.Invoiced, (story, 100m));
        await ChargeAsync(project, ProjectChargeStatus.Paid, (story, 1000m));
        await ChargeAsync(project, ProjectChargeStatus.Voided, (story, 10000m));
        await ChargeAsync(other, ProjectChargeStatus.Confirmed, (story, 100000m));

        await using var read = factory.Services.CreateAsyncScope();
        var repository = read.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var billed = await repository.ListBilledByStoryAsync(Tenant, project.Id, Ct);

        Assert.Equal(
            [new BilledStory(secondStory, 5m), new BilledStory(story, 1110m)], billed.OrderBy(row => row.Value));
        Assert.Empty(await repository.ListBilledByStoryAsync(Guid.Parse(OtherTenantId), project.Id, Ct));
    }

    // Quien confirma ya leyó el borrador cuando otra petición lo borra: las líneas llegan a la base sin cobro al que colgarse.
    [Fact]
    public async Task ConfirmingADraftThatWasDeletedInFlightIsAConcurrencyConflict()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var draft = Draft(project.Id, 1);
        await SaveChargeAsync(factory, draft);
        var entry = await SaveEntryAsync(factory, project);
        await ClaimAsync(factory, entry.Id, draft.Id);
        var company = await SeedCompanyAsync(factory, Tenant);

        await using var confirming = factory.Services.CreateAsyncScope();
        var charges = confirming.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var charge = await charges.FindAsync(Tenant, project.Id, draft.Id, Ct);
        var claimed = Assert.Single(
            await confirming.ServiceProvider.GetRequiredService<ITimeEntryRepository>().ListByChargeForUpdateAsync(Tenant, draft.Id, Ct));

        await using (var deleting = factory.Services.CreateAsyncScope())
        {
            var repository = deleting.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
            var doomed = await repository.FindAsync(Tenant, project.Id, draft.Id, Ct);
            var released = Assert.Single(
                await deleting.ServiceProvider.GetRequiredService<ITimeEntryRepository>().ListByChargeForUpdateAsync(Tenant, draft.Id, Ct));
            project.ReleaseTimeEntry(released, draft.Id, Now.AddHours(1));
            repository.Remove(doomed!);
            await deleting.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        var line = FrozenLine(project.Stories[0].Id, Walter, 142_500.50m);
        var phase = new ChargeDraftPhase(null, "Sin fase", 1_000_000m, 50_000m, 142_500.50m, 19.25m, false);
        charges.AddLines(charge!.Confirm(
            new ProjectChargeDraft([line], [], [phase], [], new ProjectChargeAmounts(142_500.50m, 142_500.50m, 0m, 27_075.10m), 0m),
            new ProjectChargeIssuer(company, "QCode S.A.S.", true),
            advanceChargeId: null,
            Now.AddHours(2)));
        project.HoldTimeEntry(claimed, draft.Id, Now.AddHours(2));

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => confirming.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct));
        Assert.Equal("concurrency.conflict", conflict.Code);
    }

    // Sostener y soltar suben la versión del registro: una edición en vuelo y la confirmación o el borrado no ganan los dos.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEditInFlightLosesAgainstAChargeWrite(bool hold)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var draft = Draft(project.Id, 1);
        await SaveChargeAsync(factory, draft);
        var entry = await SaveEntryAsync(factory, project);
        await ClaimAsync(factory, entry.Id, draft.Id);

        await using var writing = factory.Services.CreateAsyncScope();
        await using var editing = factory.Services.CreateAsyncScope();
        var claimed = Assert.Single(
            await writing.ServiceProvider.GetRequiredService<ITimeEntryRepository>().ListByChargeForUpdateAsync(Tenant, draft.Id, Ct));
        var edited = await editing.ServiceProvider.GetRequiredService<ITimeEntryRepository>().FindAsync(Tenant, entry.StoryId, entry.Id, Ct);
        if (hold)
        {
            project.HoldTimeEntry(claimed, draft.Id, Now.AddHours(1));
        }
        else
        {
            project.ReleaseTimeEntry(claimed, draft.Id, Now.AddHours(1));
        }

        await writing.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        project.EditTimeEntry(edited!, new TimeEntryValues(Today, 30, null), Today, Now.AddHours(2), ProjectChargeStatus.Draft);

        await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => editing.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct));
    }
}
