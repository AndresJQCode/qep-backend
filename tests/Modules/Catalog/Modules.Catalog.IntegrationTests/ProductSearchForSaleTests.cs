using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Catalog.Domain;
using Modules.Catalog.Infrastructure.Persistence;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using QepApiFactory = Modules.Catalog.IntegrationTests.CatalogApiFactory;

namespace Modules.Catalog.IntegrationTests;

/// <summary>
/// Tarjeta gXTzsqKn, caso 5: la lectura de la búsqueda del POS. <c>SearchAsync</c> trae el agregado entero (con hasta 2 048 variantes
/// por producto y las escalas de cada una, una página de 60 son cientos de miles de filas) y el POS descarta lo que no vende en memoria;
/// <c>SearchForSaleAsync</c> trae sólo las variantes activas y la galería, sin escalas, y nada de lo que devuelve se guarda.
/// </summary>
public sealed class ProductSearchForSaleTests
{
    // Fijo entre pruebas: el pool lo declara (CatalogTestPool.FixedTenants).
    private static readonly Guid TenantId = ProductStoreReadsTests.TenantId;
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ReturnsOnlyActiveVariantsWithGalleryAndWithoutPriceScales()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var size = OptionDefinition.Create(TenantId, "Talla", ["M", "L"], isActive: true, Now);
        var coverFile = Guid.CreateVersion7();
        var shirt = Product.Create(
            ProductId.New(),
            TenantId,
            "Camiseta",
            ProductDetails.Empty,
            [size.Id.Value],
            [
                Variant("CAM-M", [size.Values[0].Id], isActive: true),
                Variant("CAM-L", [size.Values[1].Id], isActive: false),
            ],
            [coverFile],
            Now);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<CatalogDbContext>().OptionDefinitions.Add(size);
            scope.ServiceProvider.GetRequiredService<IProductRepository>().Add(shirt);
            await scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var activeVariant = shirt.Variants.Single(variant => variant.Code == "CAM-M");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.ExecuteSqlAsync(
                $"""
                INSERT INTO catalog.product_price_scales (id, variant_id, tenant_id, from_unit, to_unit, discount, allow_grouping)
                VALUES ({Guid.CreateVersion7()}, {activeVariant.Id.Value}, {TenantId}, 6, 48, 10, false)
                """,
                TestContext.Current.CancellationToken);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var products = read.ServiceProvider.GetRequiredService<IProductRepository>();
        var (forSale, total) = await products.SearchForSaleAsync(
            TenantId, "camis", categoryIds: null, page: 1, pageSize: 10, TestContext.Current.CancellationToken);
        var (whole, _) = await products.SearchAsync(
            TenantId, "camis", null, null, true, null, 1, 10, TestContext.Current.CancellationToken);

        Assert.Equal(1, total);
        var found = Assert.Single(forSale);
        Assert.Equal(shirt.Id, found.Id);
        Assert.Equal(["CAM-M"], found.Variants.Select(variant => variant.Code));
        Assert.All(found.Variants, variant => Assert.Empty(variant.PriceScales));
        Assert.Equal([coverFile], found.Gallery.Select(image => image.FileId));
        // El testigo: el agregado entero sí trae la variante apagada y las escalas, así que la diferencia es de la lectura nueva.
        var wholeShirt = Assert.Single(whole);
        Assert.Equal(2, wholeShirt.Variants.Count);
        Assert.NotEmpty(wholeShirt.Variants.Single(variant => variant.Code == "CAM-M").PriceScales);
    }

    [Fact]
    public async Task UsesTheSameFilterOrderAndTotalAsTheCatalogSearch()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var first = Build("Vela de soja", "VS-1");
        var second = Build("Vela de coco", "VS-2");
        var third = Build("Vela de cera", "VS-3");
        var inactive = Build("Vela apagada", "VS-4");
        inactive.Deactivate(Now.AddMinutes(1));
        var other = Build("Jabón", "JB-1");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IProductRepository>();
            foreach (var product in new[] { first, second, third, inactive, other })
            {
                repository.Add(product);
            }

            await scope.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var products = read.ServiceProvider.GetRequiredService<IProductRepository>();
        foreach (var page in new[] { 1, 2 })
        {
            var (forSale, forSaleTotal) = await products.SearchForSaleAsync(
                TenantId, "vela", categoryIds: null, page, pageSize: 2, TestContext.Current.CancellationToken);
            var (whole, wholeTotal) = await products.SearchAsync(
                TenantId, "vela", null, null, true, null, page, 2, TestContext.Current.CancellationToken);

            Assert.Equal(3, forSaleTotal);
            Assert.Equal(wholeTotal, forSaleTotal);
            Assert.Equal(whole.Select(product => product.Id), forSale.Select(product => product.Id));
        }

        // Otra empresa no aparece, y un producto apagado tampoco.
        var (none, noneTotal) = await products.SearchForSaleAsync(
            Guid.CreateVersion7(), "vela", categoryIds: null, 1, 10, TestContext.Current.CancellationToken);
        Assert.Equal((0, 0), (none.Count, noneTotal));
    }

    private static Product Build(string name, string code) =>
        Product.Create(
            ProductId.New(), TenantId, name, ProductDetails.Empty, Variant(code, [], isActive: true), [], Now);

    private static ProductVariantInput Variant(string code, IReadOnlyList<Guid> values, bool isActive) =>
        new()
        {
            Code = code,
            OptionValueIds = values,
            IsActive = isActive,
            Pricing = new ProductPricing { Prices = new Dictionary<string, decimal> { ["COP"] = 10_000m } },
        };
}
