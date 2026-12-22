using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Modules.Coordinadora.IntegrationTests;

/// <summary>
/// El doble de los dos servidores de Coordinadora (spec 2026-11-21 §11), calcado de <c>FakeSiigoApi</c>. Es un
/// <see cref="HttpMessageHandler"/> y no un doble del puerto <c>ICoordinadoraApi</c>: se instala como el handler primario del cliente
/// nombrado <c>coordinadora</c>, así que cada prueba ejerce el cliente real (sobre JSON-RPC, clasificación de respuestas) y sólo la
/// red es de mentira. Ninguna prueba llama a Coordinadora. Contesta por operación y anota todas las llamadas.
/// </summary>
internal sealed class FakeCoordinadoraApi
{
    public const string Quote = "Cotizador.cotizar";
    public const string CreateGuide = "Guias.generarGuia";
    public const string PrintLabels = "Guias.imprimirRotulos";
    public const string CancelGuide = "Guias.anularGuia";
    public const string GuideNumber = "12345678901";

    /// <summary>Un PDF mínimo: el rótulo que el doble entrega en <c>pdf_rotulo</c> y en <c>rotulos</c>.</summary>
    public static readonly byte[] LabelPdf = Encoding.ASCII.GetBytes("%PDF-1.4 rotulo de prueba");

    /// <summary>El PDF de la guía (<c>pdf_guia</c>): distinto del rótulo, para probar que no se confunden.</summary>
    public static readonly byte[] GuidePdf = Encoding.ASCII.GetBytes("%PDF-1.4 guia de prueba");

    private readonly ConcurrentDictionary<string, Func<FakeCoordinadoraCall, Task<HttpResponseMessage>>> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<FakeCoordinadoraCall> _calls = new();

    public FakeCoordinadoraApi()
    {
        On(CreateGuide, _ => Task.FromResult(GuideCreated(GuideNumber)));
    }

    public IReadOnlyCollection<FakeCoordinadoraCall> Calls => _calls;

    /// <summary>Cuántas veces se llamó esa operación (el método de JSON-RPC).</summary>
    public int CallsTo(string operation) => _calls.Count(call => call.Operation == operation);

    /// <summary>Contesta así a esa operación, hasta que se cambie. La respuesta puede esperar (para cruzar dos peticiones) o lanzar
    /// (un timeout del cliente HTTP es un <see cref="TaskCanceledException"/>).</summary>
    public void On(string operation, Func<FakeCoordinadoraCall, Task<HttpResponseMessage>> answer) => _routes[operation] = answer;

    public HttpMessageHandler CreateHandler() => new Forwarding(this);

    /// <summary>La respuesta de <c>Guias.generarGuia</c> del contrato: número, <c>pdf_guia</c> y <c>pdf_rotulo</c> (vacío si <paramref name="withLabel"/> es <c>false</c>).</summary>
    public static HttpResponseMessage GuideCreated(string guideNumber, bool withLabel = true) =>
        JsonRpc(
            HttpStatusCode.OK,
            new
            {
                jsonrpc = "2.0",
                result = new
                {
                    codigo_remision = guideNumber,
                    id_remision = 99,
                    pdf_guia = Convert.ToBase64String(GuidePdf),
                    pdf_rotulo = withLabel ? Convert.ToBase64String(LabelPdf) : string.Empty,
                    referencia = "PED-1",
                    url_terceros = string.Empty,
                },
                error = (object?)null,
                id = 0,
            });

    /// <summary>La respuesta de <c>Guias.imprimirRotulos</c> del contrato: <c>rotulos</c> en base64.</summary>
    public static HttpResponseMessage LabelPrinted(byte[] pdf) =>
        JsonRpc(
            HttpStatusCode.OK,
            new { jsonrpc = "2.0", result = new { error = false, errorMessage = string.Empty, rotulos = Convert.ToBase64String(pdf), rotulosRd = string.Empty }, error = (object?)null, id = 12345 });

    /// <summary>La respuesta de éxito de <c>Guias.anularGuia</c>, con la forma literal del contrato: <c>jsonrpc</c> número y <c>result: true</c>.
    /// No se registra por defecto: una prueba que no la pida recibe el 404 <c>no stub</c>.</summary>
    public static HttpResponseMessage GuideCancelled() =>
        JsonRpc(HttpStatusCode.OK, new { jsonrpc = 2, id = 26200, error = (object?)null, result = true });

    /// <summary>Un <c>error</c> de JSON-RPC, como el que Coordinadora contesta a una guía que no acepta.</summary>
    public static HttpResponseMessage JsonRpcError(int code, string message, HttpStatusCode status = HttpStatusCode.OK) =>
        JsonRpc(status, new { jsonrpc = "2.0", error = new { code, message }, id = 0 });

    private static HttpResponseMessage JsonRpc(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Text(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var call = new FakeCoordinadoraCall(request.RequestUri!, OperationOf(body), body);
        _calls.Enqueue(call);
        return _routes.TryGetValue(call.Operation, out var route)
            ? await route(call)
            : Text(HttpStatusCode.NotFound, "no stub");
    }

    // El método de JSON-RPC.
    private static string OperationOf(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("method", out var method) ? method.GetString() ?? string.Empty : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private sealed class Forwarding(FakeCoordinadoraApi fake) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fake.HandleAsync(request, cancellationToken);
    }
}

internal sealed record FakeCoordinadoraCall(Uri Uri, string Operation, string Body);
