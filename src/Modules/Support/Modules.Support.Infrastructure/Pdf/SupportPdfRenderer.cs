using BuildingBlocks.Application.Pdf;
using Microsoft.Extensions.Options;
using Modules.Support.Application;
using Modules.Support.Domain;

namespace Modules.Support.Infrastructure.Pdf;

/// <summary>
/// Fase 4b (H12): genera el PDF de la respuesta formal contra <c>qcode-pdf</c> (<c>POST /pdf</c>, Typst) con su propia sección y clave
/// (<see cref="SupportPdfOptions"/>). El servicio es genérico: la plantilla viaja entera en cada request, los datos van aparte en
/// <c>data</c> (que la plantilla lee con <c>json(sys.inputs.data)</c>) y el logo como asset. Sólo arma la petición y delega en el
/// cliente compartido <see cref="IQCodePdfClient"/>, que pone el transporte y la política de error.
/// </summary>
/// <remarks>
/// Un fallo (respuesta no 2xx, red caída, tiempo agotado, PDF vacío) es una <c>UpstreamServiceException</c> con
/// <c>support.reply.document_render_failed</c> (502). Ni el log ni la excepción llevan el cuerpo de la respuesta: el error del
/// compilador de Typst puede repetir textos de la carta, y la carta trae datos del solicitante. Sólo el status.
/// </remarks>
internal sealed class SupportPdfRenderer(IQCodePdfClient pdfClient, IOptions<SupportPdfOptions> options)
    : ISupportFormalReplyRenderer
{
    /// <summary>La plantilla embebida; la lee también <c>SupportFormalReplyTemplateTests</c>.</summary>
    internal static readonly string Template = ReadTemplate();

    private readonly SupportPdfOptions settings = options.Value;

    public Task<byte[]> RenderAsync(SupportFormalReplyDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        // `assets` va sólo con logo, y el request de un tenant sin logo no cambia de forma (contrato de qcode-pdf:
        // { source, data, filename, assets: { "<nombre>": "<base64>" } }). `data` viaja en camelCase: la plantilla lee
        // `data.ticketNumber` y SupportFormalReplyTemplateTests lo amarra; el cliente compartido lo serializa así.
        IReadOnlyList<QCodePdfAsset>? assets =
            document.Letterhead.Logo is { } logo ? [new QCodePdfAsset(logo.FileName, logo.Content)] : null;

        return pdfClient.RenderAsync(
            new QCodePdfRequest(
                new QCodePdfTarget(settings.BaseUrl, settings.ApiKey, TimeSpan.FromSeconds(settings.TimeoutSeconds)),
                SupportErrorCodes.ReplyDocumentRenderFailed,
                Template,
                document,
                SupportReplyDocument.FileNameFor(document.TicketNumber),
                assets),
            cancellationToken);
    }

    // La plantilla viaja dentro del ensamblado: es parte del contrato con el servicio, y un archivo suelto se pierde al publicar.
    private static string ReadTemplate()
    {
        var assembly = typeof(SupportPdfRenderer).Assembly;
        var name = Array.Find(
            assembly.GetManifestResourceNames(),
            resource => resource.EndsWith("formal-reply.typ", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The Typst template 'formal-reply.typ' is not embedded in the assembly.");

        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
