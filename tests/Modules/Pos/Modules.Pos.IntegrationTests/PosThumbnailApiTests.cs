using System.Net.Http.Json;
using System.Text.Json;
using Modules.Pos.Application;
using Modules.Storage.Application;
using static Modules.Pos.IntegrationTests.PosApiHarness;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// Spec 2026-12-03 miniaturas-pos-mayorista (R3), de punta a punta: la cuadrícula del POS y el escáner traen <c>thumbnailUrl</c>, la
/// miniatura del **mismo** archivo que <c>imageUrl</c> (publicado, del tenant y disponible), y <c>null</c> explícito cuando el
/// archivo no tiene miniatura. Los archivos se suben por la API de Storage y se publican por SQL, como en las pruebas de Catalog: el
/// endpoint de publicación copia el objeto a R2, que en una prueba no existe.
/// </summary>
public sealed class PosThumbnailApiTests
{
    // Shampoo tiene foto con miniatura; Avena, foto publicada sin miniatura (publicación anterior a las miniaturas); Jabón, sin foto.
    [Fact]
    public async Task SearchAndByCodeReturnTheThumbnailOfThePublishedPhotoAndNullWithoutIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);
        var shampooFile = await AttachPublishedPhotoAsync(factory, database, world, world.Shampoo, withThumbnail: true);
        var avenaFile = await AttachPublishedPhotoAsync(factory, database, world, world.Avena, withThumbnail: false);

        var page = await world.Admin.GetFromJsonAsync<PosPage<PosCatalogProductResponse>>(
            $"{world.Url}/products", TestContext.Current.CancellationToken);
        var scanned = await world.Admin.GetFromJsonAsync<PosProductResponse>(
            $"{world.Url}/products/by-code?code=SH-400", TestContext.Current.CancellationToken);
        var scannedWithout = await world.Admin.GetFromJsonAsync<PosProductResponse>(
            $"{world.Url}/products/by-code?code=AV-01", TestContext.Current.CancellationToken);
        var scannedNoPhoto = await world.Admin.GetFromJsonAsync<PosProductResponse>(
            $"{world.Url}/products/by-code?code=JB-03", TestContext.Current.CancellationToken);

        var shampooThumbnail = $"{PublicBaseUrl}/public/{shampooFile}/variants/thumbnail.webp";
        var shampoo = page!.Items.Single(item => item.ProductId == world.Shampoo);
        Assert.Equal($"{PublicBaseUrl}/public/{shampooFile}/original.png", shampoo.ImageUrl);
        Assert.Equal(shampooThumbnail, shampoo.ThumbnailUrl);
        Assert.Equal(shampooThumbnail, Assert.Single(shampoo.Variants).ThumbnailUrl);
        Assert.Equal(shampooThumbnail, scanned!.ThumbnailUrl);

        var avena = page.Items.Single(item => item.ProductId == world.Avena);
        Assert.Equal($"{PublicBaseUrl}/public/{avenaFile}/original.png", avena.ImageUrl);
        Assert.Null(avena.ThumbnailUrl);
        Assert.Null(Assert.Single(avena.Variants).ThumbnailUrl);
        Assert.Null(scannedWithout!.ThumbnailUrl);

        var jabon = page.Items.Single(item => item.ProductId == world.Jabon);
        Assert.Null(jabon.ImageUrl);
        Assert.Null(jabon.ThumbnailUrl);
        Assert.Null(scannedNoPhoto!.ThumbnailUrl);
    }

    // El null viaja explícito, como imageUrl: el cliente distingue «sin miniatura» de «campo que no existe».
    [Fact]
    public async Task TheThumbnailFieldTravelsAsAnExplicitNullInTheJson()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var world = await PosWorld.ArrangeAsync(factory, database);

        using var grid = JsonDocument.Parse(await world.Admin.GetStringAsync(
            $"{world.Url}/products?search=sham", TestContext.Current.CancellationToken));
        using var scan = JsonDocument.Parse(await world.Admin.GetStringAsync(
            $"{world.Url}/products/by-code?code=SH-400", TestContext.Current.CancellationToken));

        var card = grid.RootElement.GetProperty("items")[0];
        Assert.Equal(JsonValueKind.Null, card.GetProperty("thumbnailUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, card.GetProperty("variants")[0].GetProperty("thumbnailUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, scan.RootElement.GetProperty("thumbnailUrl").ValueKind);
    }

    /// <summary>Sube una foto del tenant, la deja disponible y publicada y la pone de portada del producto.</summary>
    private static async Task<Guid> AttachPublishedPhotoAsync(
        QepApiFactory factory, Testcontainers.PostgreSql.PostgreSqlContainer database, PosWorld world, Guid productId, bool withThumbnail)
    {
        using var uploader = CreateClient(
            factory, world.Tenant.OwnerUserId, world.Tenant.TenantId, [.. SeedPermissions, StoragePermissions.FileUpload]);
        var response = await uploader.PostAsJsonAsync(
            $"/api/v1/tenants/{world.Tenant.TenantId}/files",
            new { ownerId = Guid.CreateVersion7(), ownerType = "Product", name = "foto.png", mimeType = "image/png", sizeBytes = 2048 },
            TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var fileId = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
            .GetProperty("fileResourceId").GetGuid();

        await ExecuteSqlAsync(
            database,
            """
            UPDATE storage.file_resources
            SET status = 'Available', public_storage_key = @key, published_at = now()
            WHERE id = @id
            """,
            ("id", fileId),
            ("key", $"public/{fileId}/original.png"));
        if (withThumbnail)
        {
            await ExecuteSqlAsync(
                database,
                """
                INSERT INTO storage.file_variants (file_resource_id, name, storage_key, mime_type, width, height, size_bytes)
                VALUES (@id, @name, @key, 'image/webp', 320, 200, 4096)
                """,
                ("id", fileId),
                ("name", FilePublicUrls.ThumbnailVariant),
                ("key", $"files/{fileId}/variants/thumbnail.webp"));
        }

        await ExecuteSqlAsync(
            database,
            "INSERT INTO catalog.product_gallery_images (id, product_id, file_id, position) VALUES (gen_random_uuid(), @productId, @fileId, 0)",
            ("productId", productId),
            ("fileId", fileId));
        return fileId;
    }
}
