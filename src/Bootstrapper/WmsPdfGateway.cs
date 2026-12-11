using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Quotations.Infrastructure;
using Modules.Wms.Application;
using Modules.Wms.Domain;

namespace Bootstrapper;

/// <summary>
/// La salida de Bodegas hacia `qcode-pdf` (`POST /pdf`, Typst). Reutiliza la configuración de <c>Quotations:Pdf</c> (P-9): es el mismo
/// servicio y la misma clave, sin un secreto nuevo en k8s. Vive acá porque Wms no puede referenciar Quotations (WmsLayerTests) y
/// Bootstrapper es el único que ve los dos. Copia de <c>QCodePdfRenderer.RenderAsync</c> sin <c>assets</c>: una etiqueta no lleva logo.
/// </summary>
internal sealed partial class WmsPdfGateway(
    HttpClient httpClient, IOptions<QuotationsOptions> options, ILogger<WmsPdfGateway> logger) : IWmsPdfGateway
{
    // camelCase a propósito: es el contrato con la plantilla, que lee `item.warehouseCode`.
    private static readonly JsonSerializerOptions DataFormat = new(JsonSerializerDefaults.Web);

    private readonly PdfOptions settings = options.Value.Pdf;

    [LoggerMessage(Level = LogLevel.Warning, Message = "qcode-pdf could not be reached to render the labels.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "qcode-pdf did not answer before the timeout to render the labels.")]
    private static partial void LogTimeout(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "qcode-pdf rejected the labels with status {StatusCode}.")]
    private static partial void LogRejected(ILogger logger, int statusCode);

    public async Task<byte[]> RenderAsync(string source, object data, string fileName, CancellationToken ct)
    {
        var payload = new Dictionary<string, object?>
        {
            ["source"] = source,
            ["data"] = JsonSerializer.SerializeToElement(data, DataFormat),
            ["filename"] = fileName,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.BaseUrl.TrimEnd('/')}/pdf")
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.TryAddWithoutValidation("X-Api-Key", settings.ApiKey);

        // Red caída o timeout de 30 s: sin esto escapan HttpRequestException/TaskCanceledException y la API responde 500, no lo que
        // promete IWmsPdfGateway. Una cancelación del llamador (token vivo = falso) no se traga: sigue siendo cancelación.
        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, ct);
        }
        catch (HttpRequestException exception)
        {
            // El mensaje de transporte trae el host y el puerto internos: va al log, no a la excepción que llega al cliente.
            LogUnreachable(logger, exception);
            throw new WmsDomainException(WmsErrorCodes.LabelRenderFailed, "qcode-pdf could not be reached to render the labels.");
        }
        catch (TaskCanceledException exception) when (!ct.IsCancellationRequested)
        {
            LogTimeout(logger, exception);
            throw new WmsDomainException(WmsErrorCodes.LabelRenderFailed, "qcode-pdf did not answer before the timeout.");
        }

        using var _ = response;
        if (!response.IsSuccessStatusCode)
        {
            // El 400 trae `{ error, details }` con el mensaje del compilador de Typst, que puede repetir los datos de la etiqueta
            // (`HandlingUnitLabelRenderer` manda cliente, proveedor y números de orden): el cuerpo no se lee ni va al log ni a la
            // excepción, sólo el status (mismo criterio que `QCodePdfRenderer`). El diagnóstico de plantilla va por el MCP
            // `validate_typst`. La clave nunca viaja en el mensaje.
            var status = (int)response.StatusCode;
            LogRejected(logger, status);
            throw new WmsDomainException(WmsErrorCodes.LabelRenderFailed, $"qcode-pdf responded {status}.");
        }

        return await response.Content.ReadAsByteArrayAsync(ct);
    }
}
