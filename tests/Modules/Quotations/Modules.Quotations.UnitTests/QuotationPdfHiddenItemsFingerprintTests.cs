using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Tarjeta 554: la cotización con plan que oculta el precio de las fases deja de imprimir sus líneas. La marca entra a la huella
/// sólo en ese caso, para vencer el PDF guardado antes sin regenerar ningún otro.
/// </summary>
public sealed class QuotationPdfHiddenItemsFingerprintTests
{
    [Fact]
    public void WithoutHiddenItemsTheFingerprintIsAsItWas()
    {
        var content = PdfContent.Empty with { Terms = Section() };

        // Literal calculado en develop (8bf1d3959), antes de la tarjeta 554, para un contenido con la sección de términos.
        const string AsItWasBeforeCard554 = "10150a1e5f23330a122b1f10c866cbf8c591380b35754cd03cc77cef43df469a";

        Assert.Equal(AsItWasBeforeCard554, QuotationPdfSectionsBuilder.Fingerprint(content, QuotationPdfKind.Quotation));
        Assert.Equal(
            AsItWasBeforeCard554,
            QuotationPdfSectionsBuilder.Fingerprint(content, QuotationPdfKind.Quotation, null, itemsHidden: false));
        Assert.Equal(
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            QuotationPdfSectionsBuilder.Fingerprint(PdfContent.Empty, QuotationPdfKind.Quotation, null, itemsHidden: false));
    }

    [Fact]
    public void HiddenItemsChangeTheFingerprintSoTheStoredPdfIsRegenerated()
    {
        var withSection = PdfContent.Empty with { Terms = Section() };

        foreach (var content in new[] { PdfContent.Empty, withSection })
        {
            var shown = QuotationPdfSectionsBuilder.Fingerprint(content, QuotationPdfKind.Quotation, null, itemsHidden: false);
            var hidden = QuotationPdfSectionsBuilder.Fingerprint(content, QuotationPdfKind.Quotation, null, itemsHidden: true);

            Assert.NotEqual(shown, hidden);
            Assert.Matches("^[0-9a-f]{64}$", hidden);
        }

        Assert.NotEqual(
            QuotationPdfSectionsBuilder.Fingerprint(PdfContent.Empty, QuotationPdfKind.Quotation, "es-ES"),
            QuotationPdfSectionsBuilder.Fingerprint(PdfContent.Empty, QuotationPdfKind.Quotation, "es-ES", itemsHidden: true));
    }

    private static PdfSection Section() =>
        new(PdfSectionKey.Terms, true, true, true, "Términos", "<p>Texto</p>");
}
