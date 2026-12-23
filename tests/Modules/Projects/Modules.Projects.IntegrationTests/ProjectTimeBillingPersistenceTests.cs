using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Modules.Projects.Infrastructure.Persistence.Migrations;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda del estado de cobro de un registro de tiempo (spec 2026-12-22, tarjeta 647, tarea 2): <c>billable</c> y
/// <c>charge_id</c>, la FK que suelta el cobro borrado, el CHECK del reclamo y que un pod viejo, que inserta sin nombrar las columnas, deje
/// un registro facturable. Nada acá escribe un cobro: el reclamo se pone por SQL.</summary>
public sealed class ProjectTimeBillingPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 20);

    /// <summary>La migración <c>AddTimeEntryBilling</c> (tarjeta 647): su <c>Up</c> sólo agrega las dos columnas a los registros de tiempo, su
    /// llave foránea, su índice y el CHECK. Nada se borra, se convierte ni se reescribe: ni un <c>DROP</c>, un <c>ALTER</c> de columna ni SQL.</summary>
    [Fact]
    public void TheUpOnlyAddsTwoColumnsAndTheirGuards()
    {
        var operations = new AddTimeEntryBilling().UpOperations;

        Assert.NotEmpty(operations);
        var columns = new List<string>();
        foreach (var operation in operations)
        {
            switch (operation)
            {
                case AddColumnOperation column:
                    Assert.Equal("project_time_entries", column.Table);
                    Assert.True(column.IsNullable || column.DefaultValue is not null, $"{column.Name} must be nullable or have a default");
                    columns.Add(column.Name);
                    break;
                case AddForeignKeyOperation foreignKey:
                    Assert.Equal("project_time_entries", foreignKey.Table);
                    Assert.Equal(ReferentialAction.SetNull, foreignKey.OnDelete);
                    break;
                case CreateIndexOperation index:
                    Assert.Equal("project_time_entries", index.Table);
                    Assert.Equal("charge_id IS NOT NULL", index.Filter);
                    break;
                case AddCheckConstraintOperation check:
                    Assert.Equal("project_time_entries", check.Table);
                    Assert.Equal("CK_project_time_entries_claim", check.Name);
                    break;
                default:
                    Assert.Fail($"Unexpected operation in the Up: {operation.GetType().Name}");
                    break;
            }
        }

        Assert.Equal(["billable", "charge_id"], columns.Order());
        var billable = operations.OfType<AddColumnOperation>().Single(column => column.Name == "billable");
        Assert.Equal(true, billable.DefaultValue);
        Assert.False(billable.IsNullable);
    }

    private static async Task<Project> SaveNewProjectAsync(QepApiFactory factory)
    {
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        return project;
    }

    /// <summary>Un registro guardado por el repositorio; <paramref name="before"/> corre antes de insertarlo (apartarlo, por ejemplo).</summary>
    private static async Task<TimeEntry> SaveEntryAsync(QepApiFactory factory, Project project, Action<TimeEntry>? before = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var entry = project.LogTime(project.Stories[0].Id, Walter, new TimeEntryValues(Today, 60, null), Today, Now);
        before?.Invoke(entry);
        scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return entry;
    }

    private static async Task<Guid> SaveChargeAsync(QepApiFactory factory, Guid projectId, long number = 1)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var charge = ProjectCharge.Mark(
            Tenant, projectId, number, ProjectChargeKind.Milestone, "Anticipo", "USD",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Guid.CreateVersion7(), null, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return charge.Id;
    }

    private static async Task<(bool Billable, Guid? ChargeId)> ReadAsync(QepApiFactory factory, Guid entryId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>();
        var entry = await context.TimeEntries.AsNoTracking().FirstAsync(row => row.Id == entryId, TestContext.Current.CancellationToken);
        return (entry.Billable, entry.ChargeId);
    }

    [Fact]
    public async Task ARowInsertedWithoutTheNewColumnsIsBillableAndFree()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var entryId = Guid.CreateVersion7();

        // Un pod viejo inserta sin nombrar las columnas nuevas: la base pone el valor por defecto.
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_time_entries (id, tenant_id, project_id, story_id, member_id, date, minutes, note, source, version, created_at, updated_at)
            VALUES ('{entryId}', '{Tenant}', '{project.Id}', '{project.Stories[0].Id}', '{Walter}', '2026-12-19', 30, NULL, 'Manual', 1, now(), now())
            """);

        Assert.Equal((true, (Guid?)null), await ReadAsync(factory, entryId));
    }

    [Fact]
    public async Task ANewEntryIsStoredBillable()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);

        var entry = await SaveEntryAsync(factory, project);

        Assert.Equal((true, (Guid?)null), await ReadAsync(factory, entry.Id));
    }

    [Fact]
    public async Task FalseIsStoredAsFalseOnInsertAndOnUpdate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);

        // Con un valor por defecto true en la base, EF omitiría un false al insertar y la base lo volvería true.
        var setAside = await SaveEntryAsync(factory, project, entry => project.SetTimeEntryBillable(entry, false, null, Now));
        Assert.Equal((false, (Guid?)null), await ReadAsync(factory, setAside.Id));

        var other = await SaveEntryAsync(factory, project);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>();
            var tracked = await repository.FindAsync(Tenant, project.Stories[0].Id, other.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(tracked);
            Assert.True(project.SetTimeEntryBillable(tracked, false, null, Now.AddHours(1)));
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal((false, (Guid?)null), await ReadAsync(factory, other.Id));
    }

    [Fact]
    public async Task TwoScopesSettingTheSameEntryAsideTheSecondOneGetsTheConcurrencyConflict()
    {
        // 412: dos personas apartan la misma hora a la vez. El segundo guardado ve una versión vieja (billable sube la Version) y se traduce.
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var entry = await SaveEntryAsync(factory, project);
        var storyId = project.Stories[0].Id;
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstEntry = await first.ServiceProvider.GetRequiredService<ITimeEntryRepository>().FindAsync(Tenant, storyId, entry.Id, TestContext.Current.CancellationToken);
        var secondEntry = await second.ServiceProvider.GetRequiredService<ITimeEntryRepository>().FindAsync(Tenant, storyId, entry.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(firstEntry);
        Assert.NotNull(secondEntry);

        Assert.True(project.SetTimeEntryBillable(firstEntry, false, null, Now.AddHours(1)));
        await first.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.True(project.SetTimeEntryBillable(secondEntry, false, null, Now.AddHours(2)));
        await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => second.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Equal((false, (Guid?)null), await ReadAsync(factory, entry.Id));
    }

    [Fact]
    public async Task TheDatabaseRejectsANonBillableEntryThatAChargeClaims()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var chargeId = await SaveChargeAsync(factory, project.Id);
        var entry = await SaveEntryAsync(factory, project);
        await ClaimAsync(factory, entry.Id, chargeId);

        var failure = await Assert.ThrowsAnyAsync<Exception>(
            () => ExecuteSqlAsync(factory, $"UPDATE projects.project_time_entries SET billable = false WHERE id = '{entry.Id}'"));

        var postgres = Assert.IsType<PostgresException>(failure is PostgresException ? failure : failure.InnerException);
        Assert.Equal("CK_project_time_entries_claim", postgres.ConstraintName);
        Assert.Equal((true, (Guid?)chargeId), await ReadAsync(factory, entry.Id));
    }

    [Fact]
    public async Task OneChargeClaimsManyEntriesAndDeletingItReleasesThemAll()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var chargeId = await SaveChargeAsync(factory, project.Id);
        var first = await SaveEntryAsync(factory, project);
        var second = await SaveEntryAsync(factory, project);
        await ClaimAsync(factory, first.Id, chargeId);
        await ClaimAsync(factory, second.Id, chargeId);
        Assert.Equal((true, (Guid?)chargeId), await ReadAsync(factory, second.Id));

        // El purgador (y un pod viejo) borra los cobros antes que los registros: con SET NULL el orden no importa.
        await ExecuteSqlAsync(factory, $"DELETE FROM projects.project_charges WHERE id = '{chargeId}'");

        Assert.Equal((true, (Guid?)null), await ReadAsync(factory, first.Id));
        Assert.Equal((true, (Guid?)null), await ReadAsync(factory, second.Id));
    }

    [Fact]
    public async Task TheClaimIndexIsPartialOnTheCharge()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using var command = new NpgsqlCommand(
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'projects' AND indexname = 'IX_project_time_entries_charge'", connection);
        var definition = (string?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(definition);
        Assert.Contains("charge_id IS NOT NULL", definition, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheStatusOfAClaimingChargeComesInOneQueryAndNotFromAnotherTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await SaveNewProjectAsync(factory);
        var confirmed = await SaveChargeAsync(factory, project.Id, 1);
        var paid = await SaveChargeAsync(factory, project.Id, 2);
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_charges SET status = 'Paid' WHERE id = '{paid}'");

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>();
        var statuses = await repository.FindChargeStatusesAsync(Tenant, [confirmed, paid, Guid.CreateVersion7()], TestContext.Current.CancellationToken);
        var foreign = await repository.FindChargeStatusesAsync(Guid.Parse(OtherTenantId), [confirmed, paid], TestContext.Current.CancellationToken);
        var none = await repository.FindChargeStatusesAsync(Tenant, [], TestContext.Current.CancellationToken);

        Assert.Equal(2, statuses.Count);
        Assert.Equal(ProjectChargeStatus.Confirmed, statuses[confirmed]);
        Assert.Equal(ProjectChargeStatus.Paid, statuses[paid]);
        Assert.Empty(foreign);
        Assert.Empty(none);
    }
}
