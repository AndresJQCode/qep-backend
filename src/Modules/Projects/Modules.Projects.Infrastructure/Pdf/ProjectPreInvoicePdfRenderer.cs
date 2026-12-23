using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Pdf;

/// <summary>
/// Arma el PDF de la prefactura: la plantilla Typst viaja adentro del ensamblado y los datos van aparte, porque <c>qcode-pdf</c> es
/// genérico y no guarda nada. El transporte, la clave y el código de falla son del <see cref="IProjectsPdfGateway"/>.
/// </summary>
internal sealed class ProjectPreInvoicePdfRenderer(IProjectsPdfGateway gateway) : IProjectPreInvoicePdfRenderer
{
    private static readonly string Template = ReadTemplate();

    public async Task<ProjectPreInvoicePdfFile> RenderAsync(ProjectPreInvoicePdfDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        // Sólo el número: el nombre del archivo no lleva datos del cliente.
        var fileName = $"Prefactura-{document.Number}.pdf";
        var content = await gateway.RenderAsync(Template, document, fileName, document.Logo, cancellationToken);
        return new ProjectPreInvoicePdfFile(content, fileName);
    }

    // La plantilla es parte del contrato con el servicio: un archivo suelto en disco se pierde al publicar la imagen.
    private static string ReadTemplate()
    {
        var assembly = typeof(ProjectPreInvoicePdfRenderer).Assembly;
        var name = Array.Find(
            assembly.GetManifestResourceNames(),
            resource => resource.EndsWith("pre-invoice.typ", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The Typst template 'pre-invoice.typ' is not embedded in the assembly.");

        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
