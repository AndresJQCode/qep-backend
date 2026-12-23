using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda de un envío de la prefactura (spec 2026-12-23, tarjeta 659): las columnas del envío, el hash del enlace y la
/// versión del cobro que separa dos envíos a la vez. Cada escritura va en su propio scope, como las peticiones reales.</summary>
public sealed class ProjectPreInvoiceLinkPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid Milestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly ProjectBillingPayee Payee = new(Company, new ProjectBillingAccount("Bancolombia", "100", "COP"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(Guid ProjectId, Guid ChargeId)> SaveGeneratedAsync(QepApiFactory factory)
    {
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), Milestone, null, Now);
        charge.GeneratePreInvoice(1, Payee, true, Now);
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        return (project.Id, charge.Id);
    }

    private static async Task<ProjectCharge> FindAsync(AsyncServiceScope scope, Guid projectId, Guid chargeId) =>
        Assert.IsType<ProjectCharge>(
            await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, projectId, chargeId, Ct));

    /// <summary>Marca el envío y agrega su enlace en el scope, sin guardar: el guardado A del envío.</summary>
    private static async Task SendAsync(AsyncServiceScope scope, Guid projectId, Guid chargeId, Guid sendId, string token)
    {
        var charge = await FindAsync(scope, projectId, chargeId);
        charge.SendPreInvoice(sendId, Now.AddMinutes(1));
        scope.ServiceProvider.GetRequiredService<IProjectPreInvoiceLinkRepository>().Add(ProjectPreInvoiceLink.Issue(
            sendId, Tenant, charge.LatestPreInvoice!.Id, PublicLinkTokens.HashOf(token), Now.AddMinutes(1)));
    }

    private static Task SaveAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);

    private static async Task<List<string>> StoredHashesAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ProjectsDbContext>().Database
            .SqlQueryRaw<string>("SELECT encode(token_hash, 'hex') AS \"Value\" FROM projects.project_pre_invoice_links")
            .ToListAsync(Ct);
    }

    [Fact]
    public async Task TheSendSurvivesTheRoundTrip()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (projectId, chargeId) = await SaveGeneratedAsync(factory);
        var sendId = Guid.CreateVersion7();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await SendAsync(scope, projectId, chargeId, sendId, IssuedPublicLinkToken.Token);
            await SaveAsync(scope);
        }

        await using var reading = factory.Services.CreateAsyncScope();
        var found = await FindAsync(reading, projectId, chargeId);
        var listed = Assert.Single(await reading.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .ListByProjectAsync(Tenant, projectId, Ct));

        foreach (var stored in new[] { found, listed })
        {
            var preInvoice = stored.LatestPreInvoice!;
            Assert.Equal(ProjectPreInvoiceStatus.Sent, preInvoice.Status);
            Assert.Equal(Now.AddMinutes(1), preInvoice.SentAt);
            Assert.True(stored.IsPreInvoiceLinkOpen(sendId));
            Assert.True(stored.IsPreInvoiceBeingSent(Now.AddMinutes(2)));
        }

        Assert.Equal(IssuedPublicLinkToken.TokenSha256, Assert.Single(await StoredHashesAsync(factory)));
    }

    [Fact]
    public async Task ASecondSendOfTheSameVersionIsAConcurrencyConflict()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (projectId, chargeId) = await SaveGeneratedAsync(factory);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        await SendAsync(first, projectId, chargeId, Guid.CreateVersion7(), "token-a");
        await SendAsync(second, projectId, chargeId, Guid.CreateVersion7(), "token-b");

        await SaveAsync(first);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(second));

        Assert.Equal("concurrency.conflict", conflict.Code);
        Assert.Single(await StoredHashesAsync(factory));
    }
}
