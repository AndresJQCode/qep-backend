using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Domain;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Las cotizaciones aprobadas que Proyectos pide para su lista (<c>ListApprovedProjectPlansAsync</c>) cuando una no se puede leer
/// (tarjeta 812), contra Postgres real.</summary>
public sealed class ApprovedProjectPlansReadTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnUnreadableQuotationIsLeftOutAndLoggedAndTheOthersKeepTheirOrder()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, ownerUserId, manager) = await RegisterTenantAsync(factory, ProjectManagerPermissions);
        using var _ = manager;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Projects);
        var clientId = await CreateActiveCustomerAsync(manager, tenantId);
        var leadId = await ExternalOrderServiceTests.OwnerMembershipIdAsync(factory, tenantId, ownerUserId);
        var (estimatorId, _) = await SeedProjectMemberAsync(factory, tenantId, "Estela Estimadora");

        async Task<Guid> ApprovedAsync(string name)
        {
            var plan = await CreateAsync(
                manager, tenantId,
                new
                {
                    clientId,
                    name,
                    clientRequest = "Un portal para que los pacientes agenden y consulten sus citas.",
                    leadMemberId = leadId,
                    estimatorMemberId = estimatorId,
                    promisedOn = "2027-02-01",
                });
            await ExecuteSqlAsync(factory, $"UPDATE quotations.quotations SET status = 'Approved' WHERE id = '{plan.Id}'");
            return plan.Id;
        }

        var oldest = await ApprovedAsync("La primera");
        var broken = await ApprovedAsync("Cotización rota");
        var newest = await ApprovedAsync("La tercera");
        // ExecuteSqlRaw: las llaves del SQL van dobles.
        await ExecuteSqlAsync(
            factory,
            $$$"""UPDATE quotations.quotations SET project_plan_pricing = '{{"billingMode": "Weekly"}}' WHERE id = '{{{broken}}}'""");
        var logger = new RecordingLogger<QuotationRepository>();
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = new QuotationRepository(scope.ServiceProvider.GetRequiredService<QuotationsDbContext>(), logger);

        var approved = await repository.ListApprovedProjectPlansAsync(tenantId, Ct);
        var elsewhere = await repository.ListApprovedProjectPlansAsync(Guid.CreateVersion7(), Ct);

        Assert.Equal([newest, oldest], approved.Select(quotation => quotation.Id.Value));
        Assert.Empty(elsewhere);
        var error = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Equal(broken, error.State["QuotationId"]);
        Assert.DoesNotContain("Cotización rota", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Weekly", error.Message, StringComparison.Ordinal);
    }
}
