using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Spec 2026-12-03 miniaturas-producto: la línea de cotización (y la del pedido, que reutiliza el composer) trae la miniatura
/// de la foto de su variante para que las listas no bajen el original.
/// </summary>
public sealed class QuotationItemThumbnailTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheLineCarriesTheThumbnailOfItsVariant()
    {
        var item = OrderBuilders.Pending(TenantId, AdvisorId, Now).ToDto().Items.First();
        var variant = new QuotationVariantRef(
            item.VariantId, item.ProductId, "Aceite", "ACE-1", "https://cdn.example.co/a.png", [],
            ThumbnailUrl: "https://cdn.example.co/a-t.webp");

        var response = QuotationResponseComposer.ToItemResponse(
            item, new Dictionary<Guid, QuotationVariantRef> { [item.VariantId] = variant }, globalScaleFloor: null);

        Assert.Equal("https://cdn.example.co/a.png", response.ProductImageUrl);
        Assert.Equal("https://cdn.example.co/a-t.webp", response.ProductThumbnailUrl);
    }

    // La variante ya no existe: ni imagen ni miniatura, y la línea conserva lo congelado.
    [Fact]
    public void ALineWhoseVariantNoLongerExistsHasNoThumbnail()
    {
        var item = OrderBuilders.Pending(TenantId, AdvisorId, Now).ToDto().Items.First();

        var response = QuotationResponseComposer.ToItemResponse(
            item, new Dictionary<Guid, QuotationVariantRef>(), globalScaleFloor: null);

        Assert.Null(response.ProductImageUrl);
        Assert.Null(response.ProductThumbnailUrl);
    }
}
