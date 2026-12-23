using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>La empresa que factura y los ajustes de cobro (spec 2026-12-23, tarjeta 650).</summary>
public sealed class ProjectBillingSettingsApiTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheIssuerOfAQuotedProjectIsTheOneFrozenInTheQuotation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Executed);
        // La empresa deja de cobrar IVA después de la aprobación: la cotización ya lo había congelado.
        var company = Guid.Empty;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var plan = await scope.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>().FindAsync(Tenant, setup.Quotation.Id, Ct);
            company = plan!.Issuer!.CompanyId;
        }

        await ExecuteSqlAsync(factory, $"UPDATE companies.companies SET charges_vat = false WHERE id = '{company}'");

        await using var read = factory.Services.CreateAsyncScope();
        var frozen = await read.ServiceProvider.GetRequiredService<IProjectsBillingPlanSource>().FindAsync(Tenant, setup.Quotation.Id, Ct);

        Assert.Equal(new ProjectsBillingIssuer(company, "Bancolombia", "100-USD", "USD", "CO", true), frozen!.Issuer);
    }
}
