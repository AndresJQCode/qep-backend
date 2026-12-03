using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Storage.Application;

namespace Modules.Purchases.IntegrationTests.Linked;

/// <summary>
/// Spec 2026-12-03 miniaturas-pos-mayorista (R3), de punta a punta: el catálogo del mayorista que ve el distribuidor trae
/// <c>thumbnailUrl</c>, la miniatura del **mismo** archivo que <c>imageUrl</c> (publicado, del mayorista y disponible), y <c>null</c>
/// explícito cuando no la tiene. Los archivos se suben por la API de Storage del mayorista y se publican por SQL, como en las
/// pruebas de Catalog: el endpoint de publicación copia el objeto a R2, que en una prueba no existe.
/// </summary>
public sealed class SupplierCatalogThumbnailApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PurchasesApiHarness.QepApiFactory Factory => host.Factory;

    // ACE-1 tiene foto con miniatura; JAB-2, foto publicada sin miniatura; SAL-3, sin foto.
    [Fact]
    public async Task TheCatalogCarriesTheThumbnailOfThePublishedPhotoAndNullWithoutIt()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var aceiteFile = await AttachPublishedPhotoAsync(world, world.VariantA, withThumbnail: true);
        var jabonFile = await AttachPublishedPhotoAsync(world, world.VariantB, withThumbnail: false);

        var page = await world.Buyer.GetFromJsonAsync<SupplierCatalogPageDto>(world.CatalogUrl(), Ct);

        var aceite = page!.Items.Single(item => item.VariantId == world.VariantA);
        Assert.Equal($"{PurchasesApiHarness.PublicBaseUrl}/public/{aceiteFile}/original.png", aceite.ImageUrl);
        Assert.Equal($"{PurchasesApiHarness.PublicBaseUrl}/public/{aceiteFile}/variants/thumbnail.webp", aceite.ThumbnailUrl);

        var jabon = page.Items.Single(item => item.VariantId == world.VariantB);
        Assert.Equal($"{PurchasesApiHarness.PublicBaseUrl}/public/{jabonFile}/original.png", jabon.ImageUrl);
        Assert.Null(jabon.ThumbnailUrl);

        var sal = page.Items.Single(item => item.VariantId == world.VariantC);
        Assert.Null(sal.ImageUrl);
        Assert.Null(sal.ThumbnailUrl);
    }

    // El null viaja explícito, como imageUrl: el cliente distingue «sin miniatura» de «campo que no existe».
    [Fact]
    public async Task TheThumbnailFieldTravelsAsAnExplicitNullInTheJson()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        await AttachPublishedPhotoAsync(world, world.VariantA, withThumbnail: true);

        using var document = JsonDocument.Parse(await world.Buyer.GetStringAsync(world.CatalogUrl(), Ct));

        var items = document.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, item => item.GetProperty("thumbnailUrl").ValueKind == JsonValueKind.String);
        Assert.Contains(items, item => item.GetProperty("thumbnailUrl").ValueKind == JsonValueKind.Null);
    }

    /// <summary>Sube una foto del mayorista, la deja disponible y publicada y la pone de portada del producto de la variante.</summary>
    private async Task<Guid> AttachPublishedPhotoAsync(LinkedPurchasesHarness.LinkedWorld world, Guid variantId, bool withThumbnail)
    {
        using var uploader = PurchasesApiHarness.CreateClient(
            Factory, world.WholesalerTenant.SubjectId, world.WholesalerTenant.TenantId, StoragePermissions.FileUpload);
        var response = await uploader.PostAsJsonAsync(
            $"/api/v1/tenants/{world.WholesalerTenant.TenantId}/files",
            new { ownerId = Guid.CreateVersion7(), ownerType = "Product", name = "foto.png", mimeType = "image/png", sizeBytes = 2048 },
            Ct);
        await LinkedPurchasesHarness.EnsureSuccessAsync(response);
        var fileId = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("fileResourceId").GetGuid();

        var key = $"public/{fileId}/original.png";
        await PurchasesApiHarness.ExecuteAsync(
            Factory,
            $"""
            UPDATE storage.file_resources
            SET status = 'Available', public_storage_key = {key}, published_at = now()
            WHERE id = {fileId}
            """);
        if (withThumbnail)
        {
            var thumbnailKey = $"files/{fileId}/variants/thumbnail.webp";
            await PurchasesApiHarness.ExecuteAsync(
                Factory,
                $"""
                INSERT INTO storage.file_variants (file_resource_id, name, storage_key, mime_type, width, height, size_bytes)
                VALUES ({fileId}, {FilePublicUrls.ThumbnailVariant}, {thumbnailKey}, 'image/webp', 320, 200, 4096)
                """);
        }

        await PurchasesApiHarness.ExecuteAsync(
            Factory,
            $"""
            INSERT INTO catalog.product_gallery_images (id, product_id, file_id, position)
            SELECT gen_random_uuid(), product_id, {fileId}, 0 FROM catalog.product_variants WHERE id = {variantId}
            """);
        return fileId;
    }
}
