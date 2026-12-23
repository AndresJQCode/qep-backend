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
        settings.ChangeBilling(new ProjectBillingChange(null, company, null), null, new DateOnly(2026, 12, 20), Now);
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
}
