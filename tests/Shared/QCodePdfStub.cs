using System.Net;
using System.Text.Json;

namespace Qep.Testing;

/// <summary>
/// El borde de `qcode-pdf` en las pruebas: un handler HTTP que responde un status y un cuerpo dados, lanza un error de transporte o
/// espera hasta que lo cancelen, y recuerda cada petición que le llegó. Las pruebas nunca le pegan al servicio real: el cliente
/// compartido (<c>QCodePdfClient</c>) corre de verdad y sólo este handler es falso. Sólo datos de seed.
/// </summary>
internal sealed class QCodePdfStubHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;
    private readonly List<CapturedPdfRequest> requests = [];

    private QCodePdfStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) =>
        this.respond = respond;

    /// <summary>Las peticiones que llegaron al borde, en orden.</summary>
    public IReadOnlyList<CapturedPdfRequest> Requests
    {
        get
        {
            lock (requests)
            {
                return [.. requests];
            }
        }
    }

    /// <summary>Cuántas veces se llamó al borde.</summary>
    public int Calls => Requests.Count;

    /// <summary>La última petición, o falla si nadie llamó.</summary>
    public CapturedPdfRequest Last => Requests[^1];

    /// <summary>200 con estos bytes (por defecto, un PDF mínimo).</summary>
    public static QCodePdfStubHandler Returning(byte[]? pdf = null) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(pdf ?? [0x25, 0x50, 0x44, 0x46]) }));

    /// <summary>Un status y un cuerpo de texto: el 400 de `qcode-pdf` trae <c>{ error, details }</c> del compilador de Typst.</summary>
    public static QCodePdfStubHandler Responding(HttpStatusCode status, string body = "") =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) }));

    /// <summary>Un status con un cuerpo de bytes (para el 200 sin bytes).</summary>
    public static QCodePdfStubHandler Responding(HttpStatusCode status, byte[] body) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) }));

    /// <summary>Un error de transporte (red caída, conexión rechazada).</summary>
    public static QCodePdfStubHandler Throwing(Exception exception) =>
        new((_, _) => throw exception);

    /// <summary>No contesta nunca: sólo termina cuando cancelan la petición (el tope de tiempo de la llamada).</summary>
    public static QCodePdfStubHandler Hanging() =>
        new(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var apiKey = request.Headers.TryGetValues("X-Api-Key", out var values) ? values.FirstOrDefault() : null;
        lock (requests)
        {
            requests.Add(new CapturedPdfRequest(request.Method, request.RequestUri, apiKey, body));
        }

        return await respond(request, cancellationToken);
    }
}

/// <summary>Lo que `qcode-pdf` habría recibido.</summary>
internal sealed record CapturedPdfRequest(HttpMethod Method, Uri? Uri, string? ApiKey, string Body)
{
    public JsonElement Json() => JsonDocument.Parse(Body.Length == 0 ? "{}" : Body).RootElement;
}

/// <summary>Una fábrica que entrega siempre el mismo handler, sin importar el nombre del cliente (el del cliente compartido).</summary>
internal sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    // Sin tope en el HttpClient: igual que el cliente nombrado real, el tiempo lo pone cada llamada.
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
}
