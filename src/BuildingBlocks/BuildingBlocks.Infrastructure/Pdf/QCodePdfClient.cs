using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Application.Pdf;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Infrastructure.Pdf;

/// <summary>
/// El único cliente HTTP de <c>qcode-pdf</c> (<c>POST {BaseUrl}/pdf</c>), con una sola política de error para los cuatro módulos que lo
/// usan. Respuesta no 2xx, red caída, tiempo agotado y cuerpo vacío son <see cref="UpstreamServiceException"/> (502) con el código del
/// módulo que pidió el documento y un mensaje fijo: nunca el host ni el texto de la excepción de transporte (van al log). El cuerpo de
/// error del compilador de Typst no se lee, ni va al log ni a la respuesta: puede repetir el nombre, el NIT o la dirección del cliente.
/// La plantilla se diagnostica con las pruebas de plantilla (<c>TYPST_BIN</c>) o con el MCP <c>validate_typst</c>.
/// </summary>
/// <remarks>
/// Sin reintentos (spec 2026-12-11, D-4): un 4xx no cambia al reintentar y tras un tiempo agotado duplicaría la espera de quien mira la
/// pantalla. Sin estado: pide el <see cref="HttpClient"/> a la fábrica en cada llamada, así que el singleton es seguro.
/// </remarks>
public sealed partial class QCodePdfClient(IHttpClientFactory httpClientFactory, ILogger<QCodePdfClient> logger) : IQCodePdfClient
{
    public const string HttpClientName = "qcode-pdf";

    // camelCase a propósito: es el contrato con la plantilla, que lee `data.quotationNumber`, `data.ticketNumber`… Cambiarlo
    // rompe el `.typ` sin que falle la compilación de C#.
    private static readonly JsonSerializerOptions DataFormat = new(JsonSerializerDefaults.Web);

    [LoggerMessage(Level = LogLevel.Warning, Message = "qcode-pdf rejected the document with status {StatusCode} (requested for {FailureCode}).")]
    private static partial void LogRejected(ILogger logger, int statusCode, string failureCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "qcode-pdf could not be reached (requested for {FailureCode}).")]
    private static partial void LogUnreachable(ILogger logger, Exception exception, string failureCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "qcode-pdf did not answer before the timeout (requested for {FailureCode}).")]
    private static partial void LogTimeout(ILogger logger, string failureCode);

    /// <summary>
    /// Sin redirecciones: la clave viaja en <c>X-Api-Key</c> y un 3xx no debe llevarla a otro host (mismo motivo que Turnstile).
    /// </summary>
    public static SocketsHttpHandler CreatePrimaryHandler() => new() { AllowAutoRedirect = false };

    /// <summary>
    /// Sin tope en el <see cref="HttpClient"/>: cada módulo tiene el suyo y lo pone cada llamada
    /// (<see cref="QCodePdfTarget.Timeout"/>), con un token enlazado.
    /// </summary>
    public static void ConfigureClient(HttpClient client) => client.Timeout = Timeout.InfiniteTimeSpan;

    public async Task<byte[]> RenderAsync(QCodePdfRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Dictionary y no un anónimo: `assets` va sólo si hay alguno, y el request sin logo no cambia de forma. El contrato con
        // qcode-pdf es { source, data, filename, assets: { "<nombre>": "<base64>" } }.
        var payload = new Dictionary<string, object?>
        {
            ["source"] = request.Source,
            ["data"] = JsonSerializer.SerializeToElement(request.Data, DataFormat),
            ["filename"] = request.FileName,
        };
        if (request.Assets is { Count: > 0 } assets)
        {
            var encoded = new Dictionary<string, string>();
            foreach (var asset in assets)
            {
                encoded[asset.FileName] = Convert.ToBase64String(asset.Content);
            }

            payload["assets"] = encoded;
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, $"{request.Target.BaseUrl.Trim().TrimEnd('/')}/pdf")
        {
            Content = JsonContent.Create(payload),
        };
        message.Headers.TryAddWithoutValidation("X-Api-Key", request.Target.ApiKey);

        // El tope de esta llamada, enlazado al token del llamador: si vence el tope es «tiempo agotado»; si cancela el llamador, es
        // cancelación y no se traga.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(request.Target.Timeout);

        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(message, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                // El cuerpo (`{ error, details }` del compilador) no se lee: sólo el status.
                var status = (int)response.StatusCode;
                LogRejected(logger, status, request.FailureCode);
                throw Failed(request, $"qcode-pdf responded {status}.");
            }

            var content = await response.Content.ReadAsByteArrayAsync(limit.Token);
            if (content.Length == 0)
            {
                LogRejected(logger, (int)response.StatusCode, request.FailureCode);
                throw Failed(request, "qcode-pdf returned an empty document.");
            }

            return content;
        }
        catch (HttpRequestException exception)
        {
            // El mensaje de transporte trae el host y el puerto internos: va al log, no a la excepción que llega al cliente.
            LogUnreachable(logger, exception, request.FailureCode);
            throw Failed(request, "qcode-pdf could not be reached.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogTimeout(logger, request.FailureCode);
            throw Failed(request, "qcode-pdf did not answer before the timeout.");
        }
    }

    private static UpstreamServiceException Failed(QCodePdfRequest request, string message) => new(request.FailureCode, message);
}
