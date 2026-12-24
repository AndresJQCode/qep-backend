using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// Borrar empresas (spec 2026-12-12 y tarjeta 650): la empresa que factura un proyecto no tiene llave foránea, así que guardarla toma el
/// candado compartido de la empresa y comprueba que exista. Aquí el borrado se simula con el candado exclusivo tomado a mano y la fila de
/// <c>companies.companies</c> ya borrada, sin confirmar: el guardado tiene que esperar y, al despertar, ver la empresa borrada.
/// </summary>
public sealed class CompanyReferenceLockApiTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> DeleteHoldingExclusiveAsync(
        QepApiFactory factory, Guid companyId)
    {
        var connection = new NpgsqlConnection(factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase"));
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            command.Parameters.AddWithValue("key", CompanyReferenceLock.Protocol.KeyFor(Tenant, companyId));
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var delete = new NpgsqlCommand("DELETE FROM companies.companies WHERE id = @id", connection, transaction);
        delete.Parameters.AddWithValue("id", companyId);
        await delete.ExecuteNonQueryAsync(Ct);
        return (connection, transaction);
    }

    [Fact]
    public async Task SavingTheBillingCompanyWhileItIsDeletedSavesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        var company = await SeedCompanyAsync(factory, Tenant);
        var (connection, deletion) = await DeleteHoldingExclusiveAsync(factory, company);
        await using var ___ = connection;

        await using var scope = factory.Services.CreateAsyncScope();
        var settings = ProjectBillingSettings.Create(Tenant, project.Id, Now);
        settings.ChangeBilling(new ProjectBillingChange(null, company, null, false, false), null, new DateOnly(2026, 12, 20), Now);
        scope.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().Add(settings);
        var saving = scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);

        // Con el borrado sin confirmar, el guardado espera al candado.
        Assert.NotSame(saving, await Task.WhenAny(saving, Task.Delay(TimeSpan.FromMilliseconds(500), Ct)));
        await deletion.CommitAsync(Ct);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => saving);
        Assert.Equal("projects.billing.company_invalid", error.Code);
        await using var read = factory.Services.CreateAsyncScope();
        Assert.Null(await read.ServiceProvider.GetRequiredService<IProjectBillingSettingsRepository>().FindAsync(Tenant, project.Id, Ct));
    }

    // Tarjeta 651: el cobro confirmado congela la empresa, otra referencia sin llave foránea. Si el borrado gana la carrera no se guarda nada:
    // el cobro sigue en borrador, sin líneas, y su hora con la misma versión.
    [Fact]
    public async Task ConfirmingWhileTheCompanyIsDeletedSavesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = ProjectPersistenceTests.NewProject(
            Tenant, Guid.CreateVersion7(), await SeedCustomerAsync(factory, Tenant, "Verde Esencial S.A.S."));
        await ProjectPersistenceTests.SaveAsync(factory.Services, project);
        var company = await SeedCompanyAsync(factory, Tenant);
        var draft = ProjectCharge.StartDraft(
            Tenant, project.Id, 1, "Horas trabajadas", "COP", new DateOnly(2026, 12, 16), new DateOnly(2026, 12, 20), null, Now);
        var entry = project.LogTime(
            project.Stories[0].Id, Guid.CreateVersion7(), new TimeEntryValues(new DateOnly(2026, 12, 18), 90, null), new DateOnly(2026, 12, 20), Now);
        await using (var seeding = factory.Services.CreateAsyncScope())
        {
            seeding.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(draft);
            seeding.ServiceProvider.GetRequiredService<ITimeEntryRepository>().Add(entry);
            await seeding.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await ClaimAsync(factory, entry.Id, draft.Id);
        var (connection, deletion) = await DeleteHoldingExclusiveAsync(factory, company);
        await using var ___ = connection;

        await using var scope = factory.Services.CreateAsyncScope();
        var charges = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var charge = await charges.FindAsync(Tenant, project.Id, draft.Id, Ct);
        var claimed = Assert.Single(
            await scope.ServiceProvider.GetRequiredService<ITimeEntryRepository>().ListByChargeForUpdateAsync(Tenant, draft.Id, Ct));
        var line = FrozenLine(project.Stories[0].Id, claimed.MemberId, 142_500m);
        charges.AddLines(charge!.Confirm(
            new ProjectChargeDraft([line], [], [], [], new ProjectChargeAmounts(142_500m, 142_500m, 0m, 27_075m), 0m),
            new ProjectChargeIssuer(company, "QCode S.A.S.", true),
            advanceChargeId: null,
            Now));
        project.HoldTimeEntry(claimed, draft.Id, Now);
        var saving = scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);

        Assert.NotSame(saving, await Task.WhenAny(saving, Task.Delay(TimeSpan.FromMilliseconds(500), Ct)));
        await deletion.CommitAsync(Ct);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => saving);
        Assert.Equal("projects.billing.company_invalid", error.Code);
        await using var read = factory.Services.CreateAsyncScope();
        var stored = await read.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, project.Id, draft.Id, Ct);
        Assert.Equal((ProjectChargeStatus.Draft, 1L), (stored!.Status, stored.Version));
        Assert.Empty(await read.ServiceProvider.GetRequiredService<IProjectChargeRepository>().ListLinesAsync(Tenant, draft.Id, Ct));
        var held = Assert.Single(
            await read.ServiceProvider.GetRequiredService<ITimeEntryRepository>().ListByChargeAsync(Tenant, draft.Id, Ct));
        Assert.Equal(1, held.Version);
    }
}
