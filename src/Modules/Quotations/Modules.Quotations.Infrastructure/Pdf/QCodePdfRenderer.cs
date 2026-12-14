using BuildingBlocks.Application.Pdf;
using Microsoft.Extensions.Options;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Pdf;

/// <summary>
/// Genera el PDF de la cotización contra `qcode-pdf` (`POST /pdf`, Typst). Ese servicio es
/// genérico y compartido con el resto de las aplicaciones de QCode: no conoce la cotización ni
/// guarda plantillas, así que el markup viaja entero en cada request y los datos van aparte,
/// en `data`, que el servicio deja como `data.json` y la plantilla lee con
/// `json(sys.inputs.data)`.
///
/// Sólo arma la petición (plantilla, documento, nombre de archivo y logo como asset) y delega en el
/// cliente compartido <see cref="IQCodePdfClient"/>, que pone el transporte y la política de error.
///
/// Un fallo (respuesta no 2xx, red caída, tiempo agotado, PDF vacío) es una <c>UpstreamServiceException</c> con
/// <c>quotation.pdf.render_failed</c> (502). Ni el log ni la excepción llevan el cuerpo de la respuesta: el error del compilador de Typst
/// puede repetir el nombre, el NIT o la dirección del cliente. La plantilla se diagnostica con QuotationTemplateTests (TYPST_BIN) o con
/// `validate_typst`.
/// </summary>
internal sealed class QCodePdfRenderer(IQCodePdfClient pdfClient, IOptions<QuotationsOptions> options)
    : IQuotationPdfRenderer
{
    /// <summary>El código que el cliente compartido pone en la excepción. El frontend no lo traduce hoy: lo trata con el mensaje genérico de servidor (5xx); el código se conserva por contrato.</summary>
    internal const string RenderFailedCode = "quotation.pdf.render_failed";

    // `qcode-pdf` corta la compilación a los 15 s y el default de HttpClient son 100: sin un tope propio, un servicio caído deja
    // colgado el request de la asesora un minuto y medio.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly string Template = ReadTemplate();

    private readonly PdfOptions settings = options.Value.Pdf;

    public Task<byte[]> RenderAsync(QuotationPdfDocument document, CancellationToken cancellationToken)
    {
        // El contrato con qcode-pdf es { source, data, filename, assets: { "<nombre>": "<base64>" } }, con `assets` ausente cuando
        // no hay nada que adjuntar — el request de un tenant sin logo no cambia de forma. `data` viaja en camelCase: lo lee la
        // plantilla (`data.quotationNumber`); lo hace el cliente compartido.
        IReadOnlyList<QCodePdfAsset>? assets = document.Logo is { } logo ? [new QCodePdfAsset(logo.FileName, logo.Content)] : null;

        return pdfClient.RenderAsync(
            new QCodePdfRequest(
                new QCodePdfTarget(settings.BaseUrl, settings.ApiKey, Timeout),
                RenderFailedCode,
                Template,
                document,
                FileNameFor(document),
                assets),
            cancellationToken);
    }

    // Una sola plantilla para los dos documentos (owner): el archivo dice cuál es, igual que el membrete.
    private static string FileNameFor(QuotationPdfDocument document) =>
        QuotationPdfFileName.For(document.Kind, document.QuotationNumber, document.Language);

    // La plantilla viaja adentro del ensamblado: es parte del contrato con el servicio, no
    // configuración, y un archivo suelto en disco se pierde al publicar la imagen.
    private static string ReadTemplate()
    {
        var assembly = typeof(QCodePdfRenderer).Assembly;
        var name = Array.Find(
            assembly.GetManifestResourceNames(),
            resource => resource.EndsWith("quotation.typ", StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                "The Typst template 'quotation.typ' is not embedded in the assembly.");

        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
