using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Pdf;

/// <summary>
/// Las etiquetas de placa (spec T7 §6.1): una por página de 100×60 mm, con el código en Code 128, el pedido y el cliente. Como
/// <see cref="LocationLabelRenderer"/>: la plantilla Typst viaja adentro del ensamblado y los datos van aparte por <see cref="IWmsPdfGateway"/>.
/// </summary>
internal sealed class HandlingUnitLabelRenderer(IWmsPdfGateway gateway) : IHandlingUnitLabelRenderer
{
    private static readonly string Template = ReadTemplate();

    public Task<byte[]> RenderAsync(IReadOnlyList<HandlingUnitLabel> labels, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(labels);

        // Los nombres en minúscula inicial son el contrato con la plantilla (item.code, item.orderNumber, item.customerName): renombrar una
        // propiedad compila y deja la etiqueta en blanco sin que nada falle.
        var data = new
        {
            labels = labels.Select(label => new { code = label.Code, orderNumber = label.OrderNumber, customerName = label.CustomerName }).ToArray(),
        };
        var warehouseCode = labels.Count > 0 ? labels[0].WarehouseCode : "bodega";
        return gateway.RenderAsync(Template, data, $"placas-{warehouseCode}.pdf", ct);
    }

    private static string ReadTemplate()
    {
        var assembly = typeof(HandlingUnitLabelRenderer).Assembly;
        var name = Array.Find(
            assembly.GetManifestResourceNames(),
            resource => resource.EndsWith("handling-unit-label.typ", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The Typst template 'handling-unit-label.typ' is not embedded in the assembly.");

        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
