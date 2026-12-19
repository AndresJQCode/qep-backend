using BuildingBlocks.Infrastructure.RichText;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Tarjeta 554: el proveedor decide si el PDF de una cotización con plan lleva sus líneas (no las lleva cuando la vista oculta el
/// precio de las fases) y vence el PDF guardado de esas cotizaciones por la huella, sin tocar el de las demás.
/// </summary>
public sealed class ProjectQuotationPdfProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task APlanHidingPhasePricesRendersWithoutLinesAndKeepsThemInTheQuotation()
    {
        var quotation = PricedQuotation(showPhasePrices: false);
        var linesBefore = quotation.Items.Select(item => (item.VariantId, item.UnitPrice)).ToArray();
        var (provider, renderer, _) = NewProvider(quotation);

        await provider.EnsureCurrentAsync(quotation, TestContext.Current.CancellationToken);

        Assert.False(renderer.Last!.ShowItems);
        Assert.Empty(renderer.Last.Items);
        Assert.True(linesBefore.Length > 1);
        Assert.Equal(linesBefore, quotation.Items.Select(item => (item.VariantId, item.UnitPrice)));
    }

    [Fact]
    public async Task APlanShowingPhasePricesRendersItsLines()
    {
        var quotation = PricedQuotation(showPhasePrices: true);
        var (provider, renderer, _) = NewProvider(quotation);

        await provider.EnsureCurrentAsync(quotation, TestContext.Current.CancellationToken);

        Assert.True(renderer.Last!.ShowItems);
    }

    // La fila que dejó la versión de antes de la tarjeta 554: misma Version, huella sin la marca.
    [Fact]
    public async Task AStoredPdfOfAPlanHidingPhasePricesIsRegenerated()
    {
        var quotation = PricedQuotation(showPhasePrices: false);
        var (provider, renderer, repository) = NewProvider(quotation);
        repository.Pdf = StoredPdf(quotation);

        await provider.EnsureCurrentAsync(quotation, TestContext.Current.CancellationToken);
        Assert.Equal(1, renderer.Calls);

        await provider.EnsureCurrentAsync(quotation, TestContext.Current.CancellationToken);
        Assert.Equal(1, renderer.Calls);
    }

    [Fact]
    public async Task AStoredPdfOfAPlanShowingPhasePricesIsReused()
    {
        var quotation = PricedQuotation(showPhasePrices: true);
        var (provider, renderer, repository) = NewProvider(quotation);
        repository.Pdf = StoredPdf(quotation);

        await provider.EnsureCurrentAsync(quotation, TestContext.Current.CancellationToken);

        Assert.Equal(0, renderer.Calls);
    }

    private static Quotation PricedQuotation(bool showPhasePrices) =>
        new ProjectPricingFixtures().PricedQuotation(new ProjectClientViewSettings(showPhasePrices, ShowHours: false));

    private static QuotationPdf StoredPdf(Quotation quotation) =>
        QuotationPdf.Generate(
            quotation.Id,
            quotation.TenantId,
            "clave-vieja",
            quotation.Version,
            null,
            RegionalNumberFormat.Resolve(TenantNumberFormats.CommaDecimal),
            QuotationPdfSectionsBuilder.Fingerprint(PdfContent.Empty, QuotationPdfKind.Quotation),
            Now);

    private static (QuotationPdfProvider Provider, CountingPdfRenderer Renderer, StubQuotationRepository Repository)
        NewProvider(Quotation quotation)
    {
        var repository = new StubQuotationRepository(quotation);
        var renderer = new CountingPdfRenderer();
        var provider = new QuotationPdfProvider(
            repository,
            new StubQuotationResponseComposer(),
            renderer,
            new RecordingPdfStorage("https://r2.example.com/cot.pdf"),
            new FixedTenantClock(Now),
            new StubQuotationLogoLookup(),
            new StubTenantDirectory(),
            new StubPdfContentStore(),
            new RichTextHtmlReader());
        return (provider, renderer, repository);
    }
}
