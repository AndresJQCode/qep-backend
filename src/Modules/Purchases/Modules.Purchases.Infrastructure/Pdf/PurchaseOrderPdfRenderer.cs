using BuildingBlocks.Application.Pdf;
using Microsoft.Extensions.Options;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Infrastructure.Pdf;

/// <summary>
/// Genera el PDF de la orden de compra contra <c>qcode-pdf</c> (<c>POST /pdf</c>, Typst) con su propia sección y clave
/// (<see cref="PurchasesPdfOptions"/>). El servicio es genérico: la plantilla viaja entera en cada request y los datos van aparte en
/// <c>data</c> (la plantilla los lee con <c>json(sys.inputs.data)</c>). Sólo arma la petición y delega en el cliente compartido
/// <see cref="IQCodePdfClient"/>, que pone el transporte y la política de error.
/// </summary>
/// <remarks>
/// Un fallo (respuesta no 2xx, red caída, tiempo agotado, cuerpo vacío) es una <c>UpstreamServiceException</c> con
/// <c>purchases.order.pdf_render_failed</c> (502). Ni el log ni la excepción llevan el cuerpo de la respuesta: el error del compilador
/// de Typst puede repetir textos de la orden. Sólo el status.
/// </remarks>
internal sealed class PurchaseOrderPdfRenderer(IQCodePdfClient pdfClient, IOptions<PurchasesPdfOptions> options)
    : IPurchaseOrderPdfRenderer
{
    /// <summary>La plantilla embebida.</summary>
    internal static readonly string Template = ReadTemplate();

    private readonly PurchasesPdfOptions settings = options.Value;

    public Task<byte[]> RenderAsync(PurchaseOrderPdfDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        // `data` viaja en camelCase (contrato con la plantilla, que lee `data.number`, `data.lines`…); el cliente compartido lo
        // serializa así. La orden no lleva logo: sin assets.
        return pdfClient.RenderAsync(
            new QCodePdfRequest(
                new QCodePdfTarget(settings.BaseUrl, settings.ApiKey, TimeSpan.FromSeconds(settings.TimeoutSeconds)),
                PurchasesErrorCodes.PdfRenderFailed,
                Template,
                document,
                $"{document.Number}.pdf"),
            cancellationToken);
    }

    // La plantilla viaja dentro del ensamblado: es parte del contrato con el servicio, y un archivo suelto se pierde al publicar.
    private static string ReadTemplate()
    {
        var assembly = typeof(PurchaseOrderPdfRenderer).Assembly;
        var name = Array.Find(
            assembly.GetManifestResourceNames(),
            resource => resource.EndsWith("purchase-order.typ", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The Typst template 'purchase-order.typ' is not embedded in the assembly.");

        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
