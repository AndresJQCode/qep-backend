using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Tarjeta 611: la tabla <c>purchases.supplier_products</c> por el repositorio y el unit of work reales. Los dos choques de
/// unicidad se traducen por nombre de índice, y los bloqueos de <c>FOR UPDATE</c> se toman en el orden del id.
/// </summary>
public sealed class SupplierProductPersistenceTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task ALinkedAndAPendingRowRoundTrip()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var supplierVariantA = Guid.NewGuid();
        var supplierVariantB = Guid.NewGuid();
        await AddAsync(
            SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, supplierVariantA, "001", scenario.VariantA, Now));
        await AddAsync(
            SupplierProduct.ForNewProduct(
                scenario.TenantId, scenario.SupplierId, supplierVariantB, "002", " Guante nuevo ", " 002-2 ", Now));

        await using var scope = Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>();

        var found = await repository.FindManyAsync(
            scenario.TenantId, scenario.SupplierId, [supplierVariantA, supplierVariantB], Ct);
        Assert.Equal(2, found.Count);
        var linked = found.Single(link => link.SupplierVariantId == supplierVariantA);
        Assert.Equal(scenario.VariantA, linked.VariantId);
        var pending = found.Single(link => link.SupplierVariantId == supplierVariantB);
        Assert.True(pending.IsPending);
        Assert.Equal("Guante nuevo", pending.NewProductName);
        Assert.Equal("002-2", pending.NewProductCode);

        var byVariant = await repository.ListByVariantsAsync(scenario.TenantId, [scenario.VariantA, scenario.VariantB], Ct);
        Assert.Equal(supplierVariantA, Assert.Single(byVariant).SupplierVariantId);

        var codes = await repository.FindPendingCodesAsync(scenario.TenantId, ["001", "002-2", "003"], Ct);
        Assert.Equal(["002-2"], codes.ToList());

        // Otro tenant no ve nada.
        using var other = await NewScenarioAsync(Factory);
        Assert.Empty(await repository.FindManyAsync(other.TenantId, scenario.SupplierId, [supplierVariantA], Ct));
        Assert.Empty(await repository.FindPendingCodesAsync(other.TenantId, ["002-2"], Ct));
    }

    [Fact]
    public async Task TheSameSupplierVariantTwiceIsALinkConflictButAnotherSupplierIsNot()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var otherSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Otro proveedor");
        var supplierVariant = Guid.NewGuid();
        await AddAsync(SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, supplierVariant, "001", scenario.VariantA, Now));

        var conflict = await Assert.ThrowsAsync<SupplierProductLinkConflictException>(() =>
            AddAsync(SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, supplierVariant, "001", scenario.VariantB, Now)));

        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, conflict.Code);
        await AddAsync(SupplierProduct.LinkedTo(scenario.TenantId, otherSupplier, supplierVariant, "001", scenario.VariantB, Now));
    }

    [Fact]
    public async Task TwoPendingLinksWithTheSameOwnCodeAreAnOwnCodeConflict()
    {
        using var scenario = await NewScenarioAsync(Factory);
        await AddAsync(
            SupplierProduct.ForNewProduct(scenario.TenantId, scenario.SupplierId, Guid.NewGuid(), "001", "Guante", "001-2", Now));

        var conflict = await Assert.ThrowsAsync<OwnCodeTakenException>(() =>
            AddAsync(
                SupplierProduct.ForNewProduct(scenario.TenantId, scenario.SupplierId, Guid.NewGuid(), "002", "Otro", "001-2", Now)));

        Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, conflict.Code);
        Assert.Equal(["newProduct.code"], conflict.FieldErrors.Keys.ToList());
    }

    [Fact]
    public async Task TheRowsForUpdateComeTrackedInIdOrderAndSaveTheirChanges()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var supplierVariants = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        foreach (var supplierVariant in supplierVariants)
        {
            await AddAsync(
                SupplierProduct.ForNewProduct(
                    scenario.TenantId, scenario.SupplierId, supplierVariant, "001", "Guante", $"C-{supplierVariant:N}", Now));
        }

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>();
            await using var transaction = await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>()
                .BeginTransactionAsync(Ct);
            var rows = await repository.FindManyForUpdateAsync(scenario.TenantId, scenario.SupplierId, supplierVariants, Ct);

            Assert.Equal(4, rows.Count);
            Assert.Equal(rows.Select(row => row.Id.Value).Order().ToList(), rows.Select(row => row.Id.Value).ToList());
            rows[0].LinkTo(scenario.VariantA, Now.AddMinutes(1));
            await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var verify = Factory.Services.CreateAsyncScope();
        var saved = await verify.ServiceProvider.GetRequiredService<ISupplierProductRepository>()
            .ListByVariantsAsync(scenario.TenantId, [scenario.VariantA], Ct);
        var link = Assert.Single(saved);
        Assert.False(link.IsPending);
        Assert.Null(link.NewProductCode);
    }

    private async Task AddAsync(SupplierProduct link)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>().Add(link);
        await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
    }
}
