using BuildingBlocks.Application.RichText;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Deja el PDF de una cotización al día y devuelve el registro. Lo comparten exportar y enviar
/// porque los dos necesitan exactamente lo mismo, y duplicar esa decisión terminaría con uno de
/// los dos regenerando de más --o de menos-- sin que nadie lo note.
///
/// No guarda: agrega la fila al repositorio cuando es nueva y muta la existente cuando no, pero
/// el <c>SaveChangesAsync</c> lo hace el caso de uso, que es el dueño de la transacción.
/// </summary>
public interface IQuotationPdfProvider
{
    Task<QuotationPdf> EnsureCurrentAsync(
        Quotation quotation, CancellationToken cancellationToken);
}

public sealed class QuotationPdfProvider(
    IQuotationRepository repository,
    IQuotationResponseComposer composer,
    IQuotationPdfRenderer renderer,
    IQuotationPdfStorage storage,
    ITenantClock tenantClock,
    IQuotationLogoLookup logoLookup,
    ITenantDirectory tenantDirectory,
    IPdfContentStore pdfContentStore,
    IRichTextReader richTextReader)
    : IQuotationPdfProvider
{
    public async Task<QuotationPdf> EnsureCurrentAsync(
        Quotation quotation, CancellationToken cancellationToken)
    {
        var pdf = await repository.FindPdfAsync(
            quotation.TenantId, quotation.Id, cancellationToken);

        // Una lectura de Tenancy y otra de Storage por export, sin bajar bytes todavía (spec
        // 2026-09-19, decisión 9): sólo hace falta el FileId para decidir si el PDF sigue vigente.
        var logo = await logoLookup.FindAsync(quotation.TenantId, cancellationToken);
        // El formato numérico sale del tenant en cada export: es una lectura de Tenancy más (spec 2026-10-23,
        // D-R3), y lo que se imprimió queda registrado para vencer el PDF si el tenant lo cambia.
        var regional = await tenantDirectory.GetRegionalSettingsAsync(
            new TenantId(quotation.TenantId), cancellationToken);
        var numberFormat = RegionalNumberFormat.Resolve(regional?.NumberFormat);
        // Y el contenido configurable, una lectura más (spec 2026-11-16 §5.4): su huella se calcula antes de decidir, porque
        // cambiar un texto del PDF también lo vence.
        var pdfContent = await pdfContentStore.GetAsync(quotation.TenantId, cancellationToken);
        var language = regional?.Language;
        // Una cotización con plan cuya vista oculta el precio de las fases no imprime sus líneas (tarjeta 554): la regla es una sola,
        // la del dominio, y se lee aquí una vez para la huella y para el documento.
        var hidesItems = quotation.HasProjectPlan && quotation.ProjectPricing is { HidesPhasePrices: true };
        var contentFingerprint = QuotationPdfSectionsBuilder.Fingerprint(pdfContent, QuotationPdfKind.Quotation, language, hidesItems);

        // Generar cuesta una llamada de red a `qcode-pdf` mas una subida a R2, y la mayoria de
        // los pedidos son de cotizaciones que nadie toco desde el anterior.
        if (pdf is not null && !pdf.IsStaleFor(quotation.Version, logo?.FileId, numberFormat, contentFingerprint))
        {
            return pdf;
        }

        // Desde la misma respuesta que dibuja la pantalla: si el documento y la pantalla se
        // armaran por caminos distintos terminarian diciendo cosas distintas de la misma
        // cotizacion, y la diferencia la descubriria el cliente. La fecha de emisión se imprime en
        // el día del tenant (spec 2026-09-17, punto 7).
        var calendar = await tenantClock.GetAsync(quotation.TenantId, cancellationToken);
        var response = await composer.ComposeAsync(
            quotation.TenantId, quotation.ToDto(), cancellationToken);
        // Los bytes sólo se bajan acá, al regenerar — nunca sólo para decidir si hace falta.
        var logoContent = logo is null ? null : await logoLookup.ReadAsync(logo, cancellationToken);
        var pdfLogo = logo is null || logoContent is null
            ? null
            : new QuotationPdfLogo("logo" + logo.Extension, logoContent);
        // Sólo se registra el logo que de verdad se imprimió: si no se pudo leer, el PDF queda
        // sin LogoFileId, el próximo export lo ve vencido y vuelve a intentar con el logo.
        var printedLogoFileId = pdfLogo is null ? null : logo?.FileId;
        // Una cotización con plan imprime lo que ve el cliente (spec 2026-12-15 de precio): la misma vista que la pantalla, así que ni
        // tarifas, ni sugerido, ni comentarios, ni lo que pidió el cliente llegan al documento. El plan es dato de la cotización y lo
        // cubre su `Version`, que sube con cada guardado; la marca de líneas ocultas entra a la huella para vencer los PDF guardados
        // antes de la tarjeta 554, que sí las imprimían.
        var projectView = quotation.HasProjectPlan
            ? ProjectClientView.Build(
                quotation,
                // El PDF no imprime el nombre de la empresa de la consola (`CompanyName`): su emisor sale de la empresa facturadora
                // (QuotationPdfDocumentMapper, `account.CompanyName`). Por eso no se lee el nombre del tenant aquí.
                string.Empty,
                response.Client?.Name)
            : null;
        var mapped = QuotationPdfDocumentMapper.From(response, calendar, pdfLogo, numberFormat, language, projectView, hidesItems);
        var content = await renderer.RenderAsync(
            mapped with { Sections = QuotationPdfSectionsBuilder.Build(pdfContent, mapped, richTextReader) }, cancellationToken);
        var storageKey = await storage.SaveAsync(
            quotation.TenantId, quotation.Id, content, cancellationToken);

        var now = calendar.UtcNow;
        if (pdf is null)
        {
            pdf = QuotationPdf.Generate(
                quotation.Id, quotation.TenantId, storageKey, quotation.Version, printedLogoFileId, numberFormat, contentFingerprint, now);
            repository.AddPdf(pdf);
        }
        else
        {
            pdf.Regenerate(storageKey, quotation.Version, printedLogoFileId, numberFormat, contentFingerprint, now);
        }

        return pdf;
    }
}
