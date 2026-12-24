using BuildingBlocks.Application.Pdf;
using Microsoft.Extensions.Options;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Quotations.Infrastructure;

namespace Bootstrapper;

/// <summary>
/// La salida de Proyectos hacia `qcode-pdf` (tarjeta 660). Reutiliza la configuración de <c>Quotations:Pdf</c>, como
/// <see cref="WmsPdfGateway"/>: es el mismo servicio y la misma clave, sin un secreto nuevo. Vive acá porque Projects no puede referenciar
/// Quotations. Sólo arma el destino, el logo como archivo y el código de falla, y delega en <see cref="IQCodePdfClient"/>, que pone el
/// transporte y la política de error (502) que comparten todos los módulos.
/// </summary>
internal sealed class ProjectsPdfGateway(IQCodePdfClient pdfClient, IOptions<QuotationsOptions> options) : IProjectsPdfGateway
{
    // El mismo tope de Cotizaciones y Bodegas: el de HttpClient son 100 s y `qcode-pdf` corta la compilación a los 15.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly PdfOptions settings = options.Value.Pdf;

    public Task<byte[]> RenderAsync(
        string source, object data, string fileName, ProjectsPdfLogo? logo, CancellationToken cancellationToken) =>
        pdfClient.RenderAsync(
            new QCodePdfRequest(
                new QCodePdfTarget(settings.BaseUrl, settings.ApiKey, Timeout),
                ProjectsErrorCodes.PreInvoicePdfRenderFailed,
                source,
                data,
                fileName,
                logo is null ? null : [new QCodePdfAsset(logo.FileName, logo.Content)]),
            cancellationToken);
}
