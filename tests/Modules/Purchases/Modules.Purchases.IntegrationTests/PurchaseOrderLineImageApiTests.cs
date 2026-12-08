using System.Net.Http.Json;
using System.Text.Json;
using Modules.Purchases.IntegrationTests.Linked;
using Modules.Storage.Application;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Bug de la tarjeta oYyY9O2s: el detalle de la orden de compra no devuelve la foto de sus líneas. Cada <c>lines[]</c> trae
/// <c>imageUrl</c> (foto de la variante o portada del producto) y <c>thumbnailUrl</c> (miniatura del mismo archivo), y
/// <c>null</c> explícito cuando no hay. Se afirma sobre el JSON para no romper la compilación del resto mientras el DTO no tiene
/// los campos. Los archivos se suben por la API de Storage y se publican por SQL, como en
/// <see cref="SupplierCatalogThumbnailApiTests"/>.
/// </summary>
public sealed class PurchaseOrderLineImageApiTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    // Orden externa: la línea con variante propia trae la foto del catálogo del tenant; la que no tiene foto, null explícito.
    [Fact]
    public async Task TheDetailLinesCarryThePhotoOfTheirOwnVariantAndNullWithoutIt()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var fileId = await AttachPublishedPhotoAsync(scenario.Tenant, scenario.VariantA, withThumbnail: true);
        var order = await CreateOrderAsync(
            scenario.Manager,
            scenario.TenantId,
            OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m), (scenario.VariantC, 1m, 50m)));

        using var document = JsonDocument.Parse(await scenario.Manager.GetStringAsync(OrderUrl(scenario.TenantId, order.Id), Ct));

        var lines = document.RootElement.GetProperty("lines").EnumerateArray().ToList();
        var withPhoto = lines.Single(line => line.GetProperty("variantId").GetGuid() == scenario.VariantA);
        Assert.True(withPhoto.TryGetProperty("imageUrl", out var imageUrl), "lines[].imageUrl no viene en el detalle");
        Assert.Equal($"{PublicBaseUrl}/public/{fileId}/original.png", imageUrl.GetString());
        Assert.True(withPhoto.TryGetProperty("thumbnailUrl", out var thumbnailUrl), "lines[].thumbnailUrl no viene en el detalle");
        Assert.Equal($"{PublicBaseUrl}/public/{fileId}/variants/thumbnail.webp", thumbnailUrl.GetString());

        var withoutPhoto = lines.Single(line => line.GetProperty("variantId").GetGuid() == scenario.VariantC);
        Assert.Equal(JsonValueKind.Null, withoutPhoto.GetProperty("imageUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, withoutPhoto.GetProperty("thumbnailUrl").ValueKind);
    }

    // Orden vinculada sin confirmar: no hay variante propia, la foto sale de la variante del mayorista.
    [Fact]
    public async Task ALinkedDraftLineCarriesThePhotoOfTheWholesalerVariant()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        var fileId = await AttachPublishedPhotoAsync(world.WholesalerTenant, world.VariantA, withThumbnail: true);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));

        using var document = JsonDocument.Parse(await world.Buyer.GetStringAsync(OrderUrl(world.BuyerTenant.TenantId, draft.Id), Ct));

        var line = Assert.Single(document.RootElement.GetProperty("lines").EnumerateArray());
        Assert.True(line.TryGetProperty("imageUrl", out var imageUrl), "lines[].imageUrl no viene en el detalle");
        Assert.Equal($"{PublicBaseUrl}/public/{fileId}/original.png", imageUrl.GetString());
        Assert.True(line.TryGetProperty("thumbnailUrl", out var thumbnailUrl), "lines[].thumbnailUrl no viene en el detalle");
        Assert.Equal($"{PublicBaseUrl}/public/{fileId}/variants/thumbnail.webp", thumbnailUrl.GetString());
    }

    // Un archivo que no está disponible ni publicado no rompe el detalle: la línea va sin foto.
    [Fact]
    public async Task APhotoThatIsNotAvailableComesAsNullAndTheDetailStillLoads()
    {
        using var scenario = await NewScenarioAsync(Factory);
        await AttachPublishedPhotoAsync(scenario.Tenant, scenario.VariantA, withThumbnail: true, publish: false);
        var order = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m)));

        using var document = JsonDocument.Parse(await scenario.Manager.GetStringAsync(OrderUrl(scenario.TenantId, order.Id), Ct));

        AssertNoPhoto(Assert.Single(document.RootElement.GetProperty("lines").EnumerateArray()));
    }

    // La respuesta de una escritura es el mismo detalle: ya trae la foto, sin pedirlo de nuevo.
    [Fact]
    public async Task TheCreateResponseAlreadyCarriesTheLinePhoto()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var fileId = await AttachPublishedPhotoAsync(scenario.Tenant, scenario.VariantA, withThumbnail: true);

        var response = await scenario.Manager.PostAsJsonAsync(
            OrderUrl(scenario.TenantId), OrderBody(scenario.SupplierId, (scenario.VariantA, 2m, 100m)), Ct);

        await LinkedPurchasesHarness.EnsureSuccessAsync(response);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var line = Assert.Single(document.RootElement.GetProperty("lines").EnumerateArray());
        Assert.True(line.TryGetProperty("imageUrl", out var imageUrl), "lines[].imageUrl no viene en el detalle");
        Assert.Equal($"{PublicBaseUrl}/public/{fileId}/original.png", imageUrl.GetString());
        Assert.True(line.TryGetProperty("thumbnailUrl", out var thumbnailUrl), "lines[].thumbnailUrl no viene en el detalle");
        Assert.Equal($"{PublicBaseUrl}/public/{fileId}/variants/thumbnail.webp", thumbnailUrl.GetString());
    }

    // El mayorista bloqueó al distribuidor: ya no puede ver su catálogo, tampoco las fotos.
    [Fact]
    public async Task ALinkedDraftLineHasNoPhotoOnceTheRelationshipIsBlocked()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        await AttachPublishedPhotoAsync(world.WholesalerTenant, world.VariantA, withThumbnail: true);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        await world.BlockRelationshipAsync();

        using var document = JsonDocument.Parse(await world.Buyer.GetStringAsync(OrderUrl(world.BuyerTenant.TenantId, draft.Id), Ct));

        AssertNoPhoto(Assert.Single(document.RootElement.GetProperty("lines").EnumerateArray()));
    }

    // La relación sigue activa pero el producto ya no es visible para el distribuidor.
    [Fact]
    public async Task ALinkedDraftLineHasNoPhotoOnceTheWholesalerDeactivatesTheProduct()
    {
        using var world = await LinkedPurchasesHarness.NewWorldAsync(Factory);
        await AttachPublishedPhotoAsync(world.WholesalerTenant, world.VariantA, withThumbnail: true);
        var draft = await world.CreateDraftAsync((world.VariantA, 2m));
        await world.DeactivateWholesalerProductAsync(world.VariantA);

        using var document = JsonDocument.Parse(await world.Buyer.GetStringAsync(OrderUrl(world.BuyerTenant.TenantId, draft.Id), Ct));

        AssertNoPhoto(Assert.Single(document.RootElement.GetProperty("lines").EnumerateArray()));
    }

    /// <summary>Los dos campos presentes y en <c>null</c>: un campo ausente no es lo mismo.</summary>
    private static void AssertNoPhoto(JsonElement line)
    {
        Assert.True(line.TryGetProperty("imageUrl", out var imageUrl), "lines[].imageUrl no viene en el detalle");
        Assert.Equal(JsonValueKind.Null, imageUrl.ValueKind);
        Assert.True(line.TryGetProperty("thumbnailUrl", out var thumbnailUrl), "lines[].thumbnailUrl no viene en el detalle");
        Assert.Equal(JsonValueKind.Null, thumbnailUrl.ValueKind);
    }

    /// <summary>
    /// Sube una foto del tenant y la pone de portada del producto de la variante; con <paramref name="publish"/>, además la deja
    /// disponible y publicada.
    /// </summary>
    private async Task<Guid> AttachPublishedPhotoAsync(
        PurchasesTestTenant tenant, Guid variantId, bool withThumbnail, bool publish = true)
    {
        using var uploader = CreateClient(Factory, tenant.SubjectId, tenant.TenantId, StoragePermissions.FileUpload);
        var response = await uploader.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/files",
            new { ownerId = Guid.CreateVersion7(), ownerType = "Product", name = "foto.png", mimeType = "image/png", sizeBytes = 2048 },
            Ct);
        await LinkedPurchasesHarness.EnsureSuccessAsync(response);
        var fileId = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("fileResourceId").GetGuid();

        if (publish)
        {
            var key = $"public/{fileId}/original.png";
            await ExecuteAsync(
                Factory,
                $"""
                UPDATE storage.file_resources
                SET status = 'Available', public_storage_key = {key}, published_at = now()
                WHERE id = {fileId}
                """);
        }

        if (withThumbnail)
        {
            var thumbnailKey = $"files/{fileId}/variants/thumbnail.webp";
            await ExecuteAsync(
                Factory,
                $"""
                INSERT INTO storage.file_variants (file_resource_id, name, storage_key, mime_type, width, height, size_bytes)
                VALUES ({fileId}, {FilePublicUrls.ThumbnailVariant}, {thumbnailKey}, 'image/webp', 320, 200, 4096)
                """);
        }

        await ExecuteAsync(
            Factory,
            $"""
            INSERT INTO catalog.product_gallery_images (id, product_id, file_id, position)
            SELECT gen_random_uuid(), product_id, {fileId}, 0 FROM catalog.product_variants WHERE id = {variantId}
            """);
        return fileId;
    }
}
