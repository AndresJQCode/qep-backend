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

/// <summary>La persistencia del descuento del anticipo (tarjeta 655): las dos columnas de <c>project_charges</c> y su migración. Va contra
/// Postgres.</summary>
public sealed class ProjectAdvanceDiscountPersistenceTests
{
    private const string LastMigrationBeforeTheAdvance = "20261223162043_AddPreviousCutBeforeChange";

    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Walter = Guid.Parse("01900000-0000-7000-8000-0000000000b3");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ProjectCharge> FindAsync(QepApiFactory factory, Guid projectId, Guid chargeId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, projectId, chargeId, Ct))!;
    }

    [Fact]
    public async Task TheMigrationKeepsTheAmountsOfExistingCharges()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, TenantId);
        using var scope = factory.Services.CreateScope();
        var migrator = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().GetService<IMigrator>();
        await migrator.MigrateAsync(LastMigrationBeforeTheAdvance, Ct);
        var projectId = Guid.CreateVersion7();
        var confirmedId = Guid.CreateVersion7();
        var draftId = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.projects (id, tenant_id, name, status, customer_id, customer_name, responsible_member_id, last_story_number, version, created_at, updated_at)
            VALUES ('{projectId}', '{Tenant}', 'Portal', 'Active', '{Guid.CreateVersion7()}', 'Verde', '{Walter}', 1, 1, now(), now());
            INSERT INTO projects.project_charges (id, tenant_id, project_id, number, kind, status, concept, currency, base, taxable_base, exempt_base, tax_amount, period_from, period_to, version, created_at, updated_at)
            VALUES ('{confirmedId}', '{Tenant}', '{projectId}', 1, 'Executed', 'Confirmed', 'Horas', 'COP', 120000, 120000, 0, 22800, '2026-12-01', '2026-12-15', 2, now(), now()),
                   ('{draftId}', '{Tenant}', '{projectId}', 2, 'Executed', 'Draft', 'Horas', 'COP', 0, 0, 0, 0, '2026-12-16', '2026-12-20', 1, now(), now())
            """);

        await migrator.MigrateAsync(null, Ct);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT string_agg(
                number || '|' || base::text || '|' || tax_amount::text || '|' || version::text || '|' || advance_applied::text || '|'
                    || (advance_charge_id IS NULL)::text, ';' ORDER BY number)
            FROM projects.project_charges
            """,
            connection);
        Assert.Equal(
            "1|120000.00|22800.00|2|0.00|true;2|0.00|0.00|1|0.00|true", (string?)await command.ExecuteScalarAsync(Ct));
        var stored = await FindAsync(factory, projectId, confirmedId);
        Assert.Equal((0m, (Guid?)null), (stored.AdvanceApplied, stored.AdvanceChargeId));
    }

    // Quitar el pago del anticipo y confirmar un cobro que lo descuenta escriben la misma fila: gana uno y el otro choca, en los dos órdenes.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovingThePaymentAndConfirmingDoNotBothWin(bool removalFirst)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, TenantId);
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        var company = await SeedCompanyAsync(factory, Tenant);
        var today = new DateOnly(2026, 12, 20);
        var advance = ProjectCharge.Mark(
            Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(2_000_000m, 2_000_000m, 0m, 380_000m), Guid.CreateVersion7(), null, Now);
        advance.SetInvoice("FV-1024", today, Guid.CreateVersion7(), new ProjectInvoiceGate(false, false, new HashSet<Guid>(), new HashSet<Guid>()), Now);
        advance.SetPayment(today, null, today, Now);
        var draft = ProjectCharge.StartDraft(
            Tenant, project.Id, 2, "Horas trabajadas", "COP", new DateOnly(2026, 12, 16), today, null, Now);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
            charges.Add(advance);
            charges.Add(draft);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await using var removing = factory.Services.CreateAsyncScope();
        await using var confirming = factory.Services.CreateAsyncScope();
        var removed = await removing.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, project.Id, advance.Id, Ct);
        var confirmingCharges = confirming.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var held = await confirmingCharges.FindAsync(Tenant, project.Id, advance.Id, Ct);
        var confirmed = await confirmingCharges.FindAsync(Tenant, project.Id, draft.Id, Ct);
        removed!.RemovePayment(advanceInUse: false, Now.AddMinutes(1));
        held!.HoldAsAdvance(Now.AddMinutes(1));
        confirmingCharges.AddLines(confirmed!.Confirm(
            new ProjectChargeDraft(
                [FrozenLine(project.Stories[0].Id, Walter, 142_500m)],
                [],
                [],
                [],
                new ProjectChargeAmounts(0m, 0m, 0m, 0m),
                142_500m),
            new ProjectChargeIssuer(company, "QCode S.A.S.", true),
            held.Id,
            Now.AddMinutes(1)));

        var removal = removing.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();
        var confirmation = confirming.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();
        var (first, second) = removalFirst ? (removal, confirmation) : (confirmation, removal);
        await first.SaveChangesAsync(Ct);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => second.SaveChangesAsync(Ct));

        Assert.Equal("concurrency.conflict", conflict.Code);
        var storedAdvance = await FindAsync(factory, project.Id, advance.Id);
        var storedCharge = await FindAsync(factory, project.Id, draft.Id);
        Assert.Equal(4, storedAdvance.Version);
        if (removalFirst)
        {
            Assert.Equal((ProjectChargeStatus.Invoiced, (DateOnly?)null), (storedAdvance.Status, storedAdvance.PaidOn));
            Assert.Equal(
                (ProjectChargeStatus.Draft, 0m, (Guid?)null), (storedCharge.Status, storedCharge.AdvanceApplied, storedCharge.AdvanceChargeId));
        }
        else
        {
            Assert.Equal((ProjectChargeStatus.Paid, (DateOnly?)today), (storedAdvance.Status, storedAdvance.PaidOn));
            Assert.Equal(
                (ProjectChargeStatus.Confirmed, 142_500m, (Guid?)advance.Id),
                (storedCharge.Status, storedCharge.AdvanceApplied, storedCharge.AdvanceChargeId));
        }
    }

    [Fact]
    public async Task TheDiscountSurvivesTheRoundTrip()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory, TenantId);
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        var company = await SeedCompanyAsync(factory, Tenant);
        var advance = Guid.CreateVersion7();
        var draft = ProjectCharge.StartDraft(
            Tenant, project.Id, 1, "Horas trabajadas", "COP", new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 20), null, Now);
        var lines = draft.Confirm(
            new ProjectChargeDraft(
                [FrozenLine(project.Stories[0].Id, Walter, 480_000m)],
                [],
                [],
                [],
                new ProjectChargeAmounts(146_666.67m, 146_666.67m, 0m, 27_866.67m),
                333_333.33m),
            new ProjectChargeIssuer(company, "QCode S.A.S.", true),
            advance,
            Now);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
            charges.Add(draft);
            charges.AddLines(lines);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        var stored = await FindAsync(factory, project.Id, draft.Id);

        Assert.Equal((333_333.33m, advance), (stored.AdvanceApplied, stored.AdvanceChargeId!.Value));
        Assert.Equal((146_666.67m, 27_866.67m), (stored.Base, stored.TaxAmount));
    }
}
