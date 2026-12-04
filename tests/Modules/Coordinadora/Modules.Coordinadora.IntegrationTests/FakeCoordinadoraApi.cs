using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Modules.Coordinadora.IntegrationTests;

/// <summary>
/// El doble de los dos servidores de Coordinadora (spec 2026-11-21 §11), calcado de <c>FakeSiigoApi</c>. Es un
/// <see cref="HttpMessageHandler"/> y no un doble del puerto <c>ICoordinadoraApi</c>: se instala como el handler primario del cliente
/// nombrado <c>coordinadora</c>, así que cada prueba ejerce el cliente real (sobre SOAP, JSON-RPC, clasificación de respuestas) y sólo la
/// red es de mentira. Ninguna prueba llama a Coordinadora. Contesta por operación y anota todas las llamadas.
/// </summary>
internal sealed partial class FakeCoordinadoraApi
{
    public const string CreateGuide = "Guias_generarGuia";
    public const string GuideNumber = "12345678901";

    /// <summary>Un PDF mínimo: lo que el cliente reconoce como rótulo (base64 que empieza por <c>JVBERi0</c>).</summary>
    public static readonly byte[] LabelPdf = Encoding.ASCII.GetBytes("%PDF-1.4 rotulo de prueba");

    private readonly ConcurrentDictionary<string, Func<FakeCoordinadoraCall, Task<HttpResponseMessage>>> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<FakeCoordinadoraCall> _calls = new();

    public FakeCoordinadoraApi()
    {
        On(CreateGuide, _ => Task.FromResult(GuideCreated(GuideNumber)));
    }

    public IReadOnlyCollection<FakeCoordinadoraCall> Calls => _calls;

    /// <summary>Cuántas veces se llamó esa operación (<c>Guias_*</c> o el método de JSON-RPC).</summary>
    public int CallsTo(string operation) => _calls.Count(call => call.Operation == operation);

    /// <summary>Contesta así a esa operación, hasta que se cambie. La respuesta puede esperar (para cruzar dos peticiones) o lanzar
    /// (un timeout del cliente HTTP es un <see cref="TaskCanceledException"/>).</summary>
    public void On(string operation, Func<FakeCoordinadoraCall, Task<HttpResponseMessage>> answer) => _routes[operation] = answer;

    public HttpMessageHandler CreateHandler() => new Forwarding(this);

    /// <summary>La respuesta de <c>Guias_generarGuia</c> con número y rótulo, en un sobre SOAP 1.2.</summary>
    public static HttpResponseMessage GuideCreated(string guideNumber) =>
        Soap(
            HttpStatusCode.OK,
            $"<ns1:Guias_generarGuiaResponse xmlns:ns1=\"urn:coordinadora-test\"><return><codigo_remision>{guideNumber}</codigo_remision>"
            + $"<pdf_guia>{Convert.ToBase64String(LabelPdf)}</pdf_guia></return></ns1:Guias_generarGuiaResponse>");

    public static HttpResponseMessage Soap(HttpStatusCode status, string body) =>
        new(status)
        {
            Content = new StringContent(
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\"><env:Body>"
                + body + "</env:Body></env:Envelope>",
                Encoding.UTF8,
                "application/soap+xml"),
        };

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

    // SOAP: el elemento de la operación (Guias_*). JSON-RPC: el método.
    private static string OperationOf(string body)
    {
        var soap = SoapOperation().Match(body);
        if (soap.Success)
        {
            return soap.Value;
        }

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

    [GeneratedRegex("Guias_[A-Za-z]+")]
    private static partial Regex SoapOperation();

    private sealed class Forwarding(FakeCoordinadoraApi fake) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fake.HandleAsync(request, cancellationToken);
    }
}

internal sealed record FakeCoordinadoraCall(Uri Uri, string Operation, string Body);
