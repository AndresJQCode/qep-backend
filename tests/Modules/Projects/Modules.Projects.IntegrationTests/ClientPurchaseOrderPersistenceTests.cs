using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using TenantKey = Modules.Tenancy.Domain.TenantId;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda de las órdenes de compra del cliente (tarjeta 664): los datos, el candado del consecutivo que ordena dos
/// altas, el índice del número y qué archivos siguen nombrados. Cada escritura va en su propio scope, como las peticiones.</summary>
public sealed class ClientPurchaseOrderPersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly DateOnly IssuedOn = new(2026, 12, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ClientPurchaseOrderData Data(string number, decimal? amount = 9_000_000m, params Guid[] milestones) =>
        new(number, IssuedOn, amount, "COP", "Del área de compras", Guid.CreateVersion7(), "oc.pdf", milestones);

    private static ClientPurchaseOrder New(Guid projectId, ClientPurchaseOrderData data, Guid? tenant = null) =>
        ClientPurchaseOrder.Create(tenant ?? Tenant, projectId, data, DateTimeOffset.UtcNow);

    private static async Task SaveAsync(QepApiFactory factory, params ClientPurchaseOrder[] orders)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IClientPurchaseOrderRepository>();
        foreach (var order in orders)
        {
            repository.Add(order);
        }

        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static async Task<IReadOnlyList<ClientPurchaseOrder>> ReadAsync(QepApiFactory factory, Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IClientPurchaseOrderRepository>().ListByProjectAsync(Tenant, projectId, Ct);
    }

    [Fact]
    public async Task TheOrderSurvivesTheRoundTrip()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        Guid[] milestones = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        Guid[] charges = [Guid.CreateVersion7()];
        var first = New(project.Id, Data("OC-1", null, milestones));
        var second = New(project.Id, Data("OC-2"));
        second.Void("La reemplazó la OC-1", charges, DateTimeOffset.UtcNow);

        await SaveAsync(factory, first, second);

        var stored = await ReadAsync(factory, project.Id);
        var readFirst = stored.Single(order => order.Id == first.Id);
        Assert.Equal(("OC-1", IssuedOn, "COP", "Del área de compras"), (readFirst.Number, readFirst.IssuedOn, readFirst.Currency, readFirst.Note));
        Assert.Null(readFirst.Amount);
        Assert.Equal((first.FileId, "oc.pdf"), (readFirst.FileId, readFirst.FileName));
        Assert.Equal(milestones, readFirst.MilestoneIds);
        Assert.True(readFirst.IsInForce);
        var readSecond = stored.Single(order => order.Id == second.Id);
        Assert.Equal(9_000_000m, readSecond.Amount);
        Assert.False(readSecond.IsInForce);
        Assert.Equal("La reemplazó la OC-1", readSecond.VoidReason);
        Assert.Equal(charges, readSecond.VoidedChargeIds);
    }

    [Fact]
    public async Task TwoOrdersOfTheSameMilestoneAtOnceLeaveOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var milestone = Guid.CreateVersion7();

        async Task<string> CreateAsync(string number)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var writer = ActivatorUtilities.CreateInstance<ClientPurchaseOrderWriter>(scope.ServiceProvider, new SystemTester());
            try
            {
                await writer.CreateAsync(Tenant, project.Id, Data(number, 1_000m, milestone), [], Ct);
                return "saved";
            }
            catch (ProjectsDomainException exception)
            {
                return exception.Code;
            }
        }

        var outcomes = await Task.WhenAll(CreateAsync("OC-A"), CreateAsync("OC-B"));

        Assert.Equal(["projects.purchase_order.already_covered", "saved"], outcomes.Order());
        Assert.Single(await ReadAsync(factory, project.Id));
        // El candado no gasta números: el siguiente cobro toma el primero.
        await using var read = factory.Services.CreateAsyncScope();
        var unitOfWork = read.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        Assert.Equal(1, await read.ServiceProvider.GetRequiredService<IProjectChargeNumberGenerator>().NextAsync(Tenant, Ct));
    }

    [Fact]
    public async Task ALiveNumberIsNotRepeated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var first = New(project.Id, Data("OC-1"));
        await SaveAsync(factory, first);

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(() => SaveAsync(factory, New(project.Id, Data("OC-1"))));

        Assert.Equal("validation.failed", error.Code);
        Assert.Equal(["Number"], error.FieldErrors.Keys);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IClientPurchaseOrderRepository>();
            var stored = (await repository.ListByProjectForUpdateAsync(Tenant, project.Id, Ct)).Single();
            stored.Void("Era otra", [], DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await SaveAsync(factory, New(project.Id, Data("OC-1")));

        Assert.Equal(2, (await ReadAsync(factory, project.Id)).Count);
    }

    [Fact]
    public async Task TheFileOfAVoidedOrderIsStillNamed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var live = New(project.Id, Data("OC-1"));
        var voided = New(project.Id, Data("OC-2"));
        voided.Void("Error", [], DateTimeOffset.UtcNow);
        await SaveAsync(factory, live, voided);
        var unnamed = Guid.CreateVersion7();

        await using var scope = factory.Services.CreateAsyncScope();
        var named = await scope.ServiceProvider.GetRequiredService<IClientPurchaseOrderRepository>()
            .FindNamedFilesAsync(Tenant, [live.FileId, voided.FileId, unnamed], Ct);
        var ofAnotherTenant = await scope.ServiceProvider.GetRequiredService<IClientPurchaseOrderRepository>()
            .FindNamedFilesAsync(Guid.CreateVersion7(), [live.FileId], Ct);

        Assert.Equal(new[] { live.FileId, voided.FileId }.Order(), named.Order());
        Assert.Empty(ofAnotherTenant);
    }

    private sealed class SystemTester : IExecutionContext
    {
        public Guid SubjectId { get; } = Guid.CreateVersion7();

        public TenantKey TenantId => new(Tenant);

        public bool HasPermission(string permission) => true;
    }
}
