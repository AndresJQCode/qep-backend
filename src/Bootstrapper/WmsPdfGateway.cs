using BuildingBlocks.Application.Pdf;
using Microsoft.Extensions.Options;
using Modules.Quotations.Infrastructure;
using Modules.Wms.Application;
using Modules.Wms.Domain;

namespace Bootstrapper;

/// <summary>
/// La salida de Bodegas hacia `qcode-pdf`. Reutiliza la configuración de <c>Quotations:Pdf</c> (P-9): es el mismo servicio y la misma
/// clave, sin un secreto nuevo en k8s. Vive acá porque Wms no puede referenciar Quotations (WmsLayerTests) y Bootstrapper es el único
/// que ve los dos. Sólo arma el destino y el código de falla (<c>wms.label.render_failed</c>) y delega en <see cref="IQCodePdfClient"/>,
/// que pone el transporte y la política de error (502) que comparten todos los módulos. Una etiqueta no lleva logo: sin assets.
/// </summary>
internal sealed class WmsPdfGateway(IQCodePdfClient pdfClient, IOptions<QuotationsOptions> options) : IWmsPdfGateway
{
    // El tope que tenía el cliente propio: el de HttpClient son 100 s y `qcode-pdf` corta la compilación a los 15.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly PdfOptions settings = options.Value.Pdf;

    public Task<byte[]> RenderAsync(string source, object data, string fileName, CancellationToken ct) =>
        pdfClient.RenderAsync(
            new QCodePdfRequest(
                new QCodePdfTarget(settings.BaseUrl, settings.ApiKey, Timeout),
                WmsErrorCodes.LabelRenderFailed,
                source,
                data,
                fileName),
            ct);
}
