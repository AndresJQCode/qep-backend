using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda de las prefacturas (spec 2026-12-23, tarjeta 658): la ida y vuelta, el consecutivo por empresa y los índices y
/// la versión del cobro que cierran las carreras. Cada escritura va en su propio scope, como las peticiones reales.</summary>
public sealed class ProjectPreInvoicePersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly ProjectBillingAccount Account = new("Bancolombia", "100", "COP");
    private static readonly ProjectBillingPayee Payee = new(Company, Account);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ProjectCharge Charge(Guid projectId, long number, Guid milestoneId) =>
        ProjectCharge.Mark(
            Tenant, projectId, number, ProjectChargeKind.Milestone, "Anticipo", "COP",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), milestoneId, null, Now);

    private static async Task SaveChargeAsync(QepApiFactory factory, ProjectCharge charge)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static async Task<ProjectCharge> FindAsync(AsyncServiceScope scope, Guid projectId, Guid chargeId) =>
        Assert.IsType<ProjectCharge>(
            await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().FindAsync(Tenant, projectId, chargeId, Ct));

    private static Task SaveAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);

    private static async Task ChangeChargeAsync(QepApiFactory factory, Guid projectId, Guid chargeId, Action<ProjectCharge> change)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        change(await FindAsync(scope, projectId, chargeId));
        await SaveAsync(scope);
    }

    /// <summary>La compuerta de un cobro sin factura electrónica ni exigencias.</summary>
    private static ProjectInvoiceGate NoInvoices => new(false, false, new HashSet<Guid>(), new HashSet<Guid>());

    private static async Task<ProjectCharge> ReadChargeAsync(QepApiFactory factory, Guid projectId, Guid chargeId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await FindAsync(scope, projectId, chargeId);
    }

    [Fact]
    public async Task ThePreInvoiceSurvivesTheRoundTrip()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var charge = Charge(project.Id, 1, AdvanceMilestone);
        await SaveChargeAsync(factory, charge);
        await ChangeChargeAsync(factory, project.Id, charge.Id, stored => stored.GeneratePreInvoice(1, Payee, true, Now));
        await ChangeChargeAsync(factory, project.Id, charge.Id, stored => stored.RespondPreInvoice(
            ProjectPreInvoiceAnswer.ChangesRequested, "Falta la orden de compra", ProjectPreInvoiceResponder.Member, Now.AddMinutes(1)));
        await ChangeChargeAsync(factory, project.Id, charge.Id, stored =>
            stored.GeneratePreInvoice(2, new ProjectBillingPayee(Company, null), true, Now.AddMinutes(2)));
        await ChangeChargeAsync(factory, project.Id, charge.Id, stored => stored.VoidPreInvoice("Cambió la cuenta", NoInvoices, Now.AddMinutes(3)));

        var found = await ReadChargeAsync(factory, project.Id, charge.Id);
        await using var scope = factory.Services.CreateAsyncScope();
        var listed = Assert.Single(await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .ListByProjectAsync(Tenant, project.Id, Ct));

        foreach (var stored in new[] { found, listed })
        {
            Assert.Equal(5, stored.Version);
            var preInvoices = stored.PreInvoices.OrderBy(preInvoice => preInvoice.Number).ToList();
            Assert.Equal([1L, 2L], preInvoices.Select(preInvoice => preInvoice.Number));
            var (first, second) = (preInvoices[0], preInvoices[1]);
            Assert.Equal((Tenant, charge.Id, Now), (first.TenantId, first.ChargeId, first.CreatedAt));
            Assert.Equal(ProjectPreInvoiceStatus.ChangesRequested, first.Status);
            Assert.Equal(Account, first.BillingAccount);
            Assert.Equal(
                ("Falta la orden de compra", ProjectPreInvoiceResponder.Member, Now.AddMinutes(1)),
                (first.Comment, first.RespondedBy!.Value, first.RespondedAt!.Value));
            Assert.Equal(ProjectPreInvoiceStatus.Voided, second.Status);
            Assert.Null(second.BillingAccount);
            Assert.Equal(("Cambió la cuenta", Now.AddMinutes(3)), (second.VoidReason, second.VoidedAt!.Value));
        }
    }

    /// <summary>Pide un número en su propio scope y transacción; con <paramref name="commit"/> falso suelta la transacción sin confirmar.</summary>
    private static async Task<long> NextNumberAsync(QepApiFactory factory, Guid tenantId, bool commit = true)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().BeginTransactionAsync(Ct);
        var number = await scope.ServiceProvider.GetRequiredService<IProjectPreInvoiceNumberGenerator>().NextAsync(tenantId, Ct);
        if (commit)
        {
            await transaction.CommitAsync(Ct);
        }

        return number;
    }

    [Fact]
    public async Task TheNumberIsConsecutiveInTheCompanyAndReturnsIfNotCommitted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var other = Guid.Parse(OtherTenantId);

        Assert.Equal(1L, await NextNumberAsync(factory, Tenant));
        Assert.Equal(2L, await NextNumberAsync(factory, Tenant));
        Assert.Equal(1L, await NextNumberAsync(factory, other));
        Assert.Equal(3L, await NextNumberAsync(factory, Tenant, commit: false));
        Assert.Equal(3L, await NextNumberAsync(factory, Tenant));
    }

    [Fact]
    public async Task TheNumberNeedsATransaction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await using var scope = factory.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider
            .GetRequiredService<IProjectPreInvoiceNumberGenerator>()
            .NextAsync(Tenant, Ct));
    }

    [Fact]
    public async Task TwoGenerationsAtOnceLeaveOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var charge = Charge(project.Id, 1, AdvanceMilestone);
        await SaveChargeAsync(factory, charge);
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        (await FindAsync(first, project.Id, charge.Id)).GeneratePreInvoice(1, Payee, true, Now);
        (await FindAsync(second, project.Id, charge.Id)).GeneratePreInvoice(2, Payee, true, Now);

        await SaveAsync(first);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(second));

        Assert.Equal("concurrency.conflict", conflict.Code);
        var stored = await ReadChargeAsync(factory, project.Id, charge.Id);
        Assert.Equal(1L, Assert.Single(stored.PreInvoices).Number);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcceptingAndVoidingDoNotBothWin(bool acceptFirst)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var charge = Charge(project.Id, 1, AdvanceMilestone);
        charge.GeneratePreInvoice(1, Payee, true, Now);
        await SaveChargeAsync(factory, charge);
        await using var accepting = factory.Services.CreateAsyncScope();
        await using var voiding = factory.Services.CreateAsyncScope();
        (await FindAsync(accepting, project.Id, charge.Id)).RespondPreInvoice(
            ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Member, Now.AddMinutes(1));
        (await FindAsync(voiding, project.Id, charge.Id)).VoidPreInvoice("Cambió la cuenta", NoInvoices, Now.AddMinutes(1));

        var (first, second) = acceptFirst ? (accepting, voiding) : (voiding, accepting);
        await SaveAsync(first);
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(second));

        Assert.Equal("concurrency.conflict", conflict.Code);
        var stored = await ReadChargeAsync(factory, project.Id, charge.Id);
        Assert.Equal(3, stored.Version);
        Assert.Equal(
            acceptFirst ? ProjectPreInvoiceStatus.Accepted : ProjectPreInvoiceStatus.Voided, stored.LatestPreInvoice!.Status);
    }

    /// <summary>La red detrás de la versión del cobro: una vigente escrita sin pasar por el agregado.</summary>
    [Fact]
    public async Task ASecondLivePreInvoiceIsAConcurrencyConflict()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var charge = Charge(project.Id, 1, AdvanceMilestone);
        await SaveChargeAsync(factory, charge);
        await using var scope = factory.Services.CreateAsyncScope();
        var tracked = await FindAsync(scope, project.Id, charge.Id);
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            "INSERT INTO projects.project_pre_invoices (id, tenant_id, charge_id, number, status, created_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{Tenant}', '{charge.Id}', 1, 'Generated', now())");
        tracked.GeneratePreInvoice(2, Payee, true, Now);

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(scope));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }

    [Fact]
    public async Task TheSamePreInvoiceNumberTwiceIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var first = Charge(project.Id, 1, AdvanceMilestone);
        first.GeneratePreInvoice(1, Payee, true, Now);
        await SaveChargeAsync(factory, first);
        // Otro cobro con el mismo número de prefactura: sólo salta el índice del número.
        var second = Charge(project.Id, 2, DeliveryMilestone);
        second.GeneratePreInvoice(1, Payee, true, Now);

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveChargeAsync(factory, second));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }
}
