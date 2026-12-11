using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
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
/// Mismo criterio de implementación que <c>ZenviaWhatsAppSender</c>: un <c>HttpClient</c>
/// sencillo, sin <c>IHttpClientFactory</c>, que este módulo no usa en ningún otro lado.
///
/// Un fallo (respuesta no 2xx, red caída, tiempo agotado) es <c>quotation.pdf.render_failed</c> (422). Ni el log ni la excepción llevan el
/// cuerpo de la respuesta: el error del compilador de Typst puede repetir el nombre, el NIT o la dirección del cliente. Sólo el status.
/// </summary>
internal sealed partial class QCodePdfRenderer(
    HttpClient httpClient, IOptions<QuotationsOptions> options, ILogger<QCodePdfRenderer> logger)
    : IQuotationPdfRenderer
{
    // camelCase a propósito: es el contrato con la plantilla, que lee `data.quotationNumber`.
    // Cambiarlo acá rompe el `.typ` sin que falle la compilación de C#.
    private static readonly JsonSerializerOptions DataFormat = new(JsonSerializerDefaults.Web);

    private static readonly string Template = ReadTemplate();

    private readonly PdfOptions settings = options.Value.Pdf;

    [LoggerMessage(Level = LogLevel.Warning, Message = "qcode-pdf rejected the quotation document with status {StatusCode}.")]
    private static partial void LogRejected(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "qcode-pdf could not be reached to render the quotation.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    public async Task<byte[]> RenderAsync(
        QuotationPdfDocument document, CancellationToken cancellationToken)
    {
        // Dictionary y no un anónimo: el request necesita una propiedad `assets` condicional, y
        // dos formas anónimas distintas no comparten tipo estático. El contrato con qcode-pdf
        // (README.md:32, Services/TypstService.cs:106-129, verificado el 2026-09-19) es
        // { source, data, filename, assets: { "<nombre>": "<base64>" } }, con `assets` ausente
        // cuando no hay nada que adjuntar — el request de un tenant sin logo no cambia de forma.
        var payload = new Dictionary<string, object?>
        {
            ["source"] = Template,
            ["data"] = JsonSerializer.SerializeToElement(document, DataFormat),
            ["filename"] = FileNameFor(document),
        };
        if (document.Logo is { } logo)
        {
            payload["assets"] = new Dictionary<string, string>
            {
                [logo.FileName] = Convert.ToBase64String(logo.Content),
            };
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"{settings.BaseUrl.TrimEnd('/')}/pdf")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.TryAddWithoutValidation("X-Api-Key", settings.ApiKey);

        // Red caída o tiempo agotado: sin esto escapan HttpRequestException/TaskCanceledException y la API responde 500. Una
        // cancelación del llamador (token cancelado) no se traga: sigue siendo cancelación.
        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogUnreachable(logger, exception);
            throw new QuotationsDomainException(
                "quotation.pdf.render_failed", "qcode-pdf could not be reached to render the quotation.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                // El 400 trae `{ error, details }` con el mensaje del compilador de Typst. Sin esto el caso de uso seguiría con un
                // cuerpo que no es un PDF y el cliente recibiría un adjunto roto, que es un fallo mucho más caro de diagnosticar.
                // El cuerpo no se lee: puede repetir datos del cliente (nombre, NIT, dirección) y no debe ir a la respuesta ni al
                // log. La plantilla se diagnostica con QuotationTemplateTests (TYPST_BIN) o con `validate_typst`.
                var status = (int)response.StatusCode;
                LogRejected(logger, status);
                throw new QuotationsDomainException("quotation.pdf.render_failed", $"qcode-pdf responded {status}.");
            }

            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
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
