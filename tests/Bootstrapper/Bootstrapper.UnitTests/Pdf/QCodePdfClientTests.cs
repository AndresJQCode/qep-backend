using System.Net;
using BuildingBlocks.Application;
using BuildingBlocks.Application.Pdf;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Qep.Testing;

namespace Bootstrapper.UnitTests.Pdf;

/// <summary>
/// El único cliente de <c>qcode-pdf</c>: una sola política de error para los cuatro módulos que lo usan. Lo que se prueba es lo que ve
/// quien llama: el contrato con el servicio (URL, clave, cuerpo) y que cualquier falla llegue como <see cref="UpstreamServiceException"/>
/// (502) con un mensaje fijo, sin el cuerpo del compilador de Typst ni el host interno. Sólo el handler HTTP, el borde, es falso.
/// </summary>
public sealed class QCodePdfClientTests
{
    private const string FailureCode = "documents.pdf.render_failed";

    // El `{ error, details }` que devuelve qcode-pdf cuando Typst no compila: `details` repite textos del documento.
    private const string TypstErrorBody =
        """{"error":"Error compilando documento Typst","details":"Comercializadora del Norte S.A.S."}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Sample(string QuotationNumber);

    private sealed class CapturingLogger : ILogger<QCodePdfClient>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static QCodePdfClient ClientOver(QCodePdfStubHandler handler, ILogger<QCodePdfClient>? logger = null) =>
        new(new SingleClientFactory(handler), logger ?? NullLogger<QCodePdfClient>.Instance);

    private static QCodePdfRequest RequestFor(
        TimeSpan? timeout = null,
        string baseUrl = "https://pdf.test",
        IReadOnlyList<QCodePdfAsset>? assets = null) =>
        new(
            new QCodePdfTarget(baseUrl, "clave-de-prueba", timeout ?? TimeSpan.FromSeconds(30)),
            FailureCode,
            "#let x = 1",
            new Sample("QUO-2026-0002"),
            "documento.pdf",
            assets);

    [Fact]
    public async Task ASuccessfulAnswerReturnsItsBytes()
    {
        var client = ClientOver(QCodePdfStubHandler.Returning([0x25, 0x50, 0x44, 0x46]));

        var pdf = await client.RenderAsync(RequestFor(), Ct);

        Assert.Equal(new byte[] { 0x25, 0x50, 0x44, 0x46 }, pdf);
    }

    [Fact]
    public async Task ItPostsSourceDataAndFilenameWithTheKeyToThePdfRoute()
    {
        var handler = QCodePdfStubHandler.Returning();
        var client = ClientOver(handler);

        await client.RenderAsync(RequestFor(baseUrl: " https://pdf.test/ "), Ct);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://pdf.test/pdf", sent.Uri?.ToString());
        Assert.Equal("clave-de-prueba", sent.ApiKey);
        var body = sent.Json();
        Assert.Equal("#let x = 1", body.GetProperty("source").GetString());
        Assert.Equal("documento.pdf", body.GetProperty("filename").GetString());
        Assert.Equal("QUO-2026-0002", body.GetProperty("data").GetProperty("quotationNumber").GetString());
    }

    [Fact]
    public async Task AssetsTravelAsBase64OnlyWhenThereAreAny()
    {
        var withLogo = QCodePdfStubHandler.Returning();
        await ClientOver(withLogo).RenderAsync(
            RequestFor(assets: [new QCodePdfAsset("logo.png", [0x89, 0x50, 0x4E, 0x47])]), Ct);
        var without = QCodePdfStubHandler.Returning();
        await ClientOver(without).RenderAsync(RequestFor(), Ct);

        Assert.Equal(
            Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]),
            withLogo.Last.Json().GetProperty("assets").GetProperty("logo.png").GetString());
        Assert.False(without.Last.Json().TryGetProperty("assets", out _));
    }

    [Fact]
    public async Task ARejectionIsAnUpstreamFailureWithTheCallersCodeAndOnlyTheStatus()
    {
        var client = ClientOver(QCodePdfStubHandler.Responding(HttpStatusCode.BadRequest, TypstErrorBody));

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() => client.RenderAsync(RequestFor(), Ct));

        Assert.Equal(FailureCode, error.Code);
        Assert.Equal("qcode-pdf responded 400.", error.Message);
        Assert.DoesNotContain("Comercializadora", error.Message);
    }

    // El cuerpo del 400 repite datos del documento (cliente, NIT, dirección): no se lee, y el log lleva sólo el status y el código.
    [Fact]
    public async Task ARejectionLogsTheStatusAndTheCodeButNeverTheBody()
    {
        var logger = new CapturingLogger();
        var client = ClientOver(QCodePdfStubHandler.Responding(HttpStatusCode.BadRequest, TypstErrorBody), logger);

        await Assert.ThrowsAsync<UpstreamServiceException>(() => client.RenderAsync(RequestFor(), Ct));

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("400", entry.Message);
        Assert.Contains(FailureCode, entry.Message);
        Assert.DoesNotContain("Comercializadora", entry.Message);
        Assert.DoesNotContain("Typst", entry.Message);
    }

    // El mensaje de transporte trae el host y el puerto internos de qcode-pdf: va al log, no a la excepción que llega al cliente.
    [Fact]
    public async Task ANetworkFailureIsAnUpstreamFailureWithoutTheTransportMessage()
    {
        var client = ClientOver(QCodePdfStubHandler.Throwing(new HttpRequestException(
            "No connection could be made because the target machine actively refused it. (pdf.internal.svc:8080)")));

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() => client.RenderAsync(RequestFor(), Ct));

        Assert.Equal(FailureCode, error.Code);
        Assert.Equal("qcode-pdf could not be reached.", error.Message);
        Assert.DoesNotContain("pdf.internal.svc", error.Message);
    }

    [Fact]
    public async Task ATimeoutIsAnUpstreamFailure()
    {
        var client = ClientOver(QCodePdfStubHandler.Hanging());

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => client.RenderAsync(RequestFor(timeout: TimeSpan.FromMilliseconds(100)), Ct));

        Assert.Equal(FailureCode, error.Code);
        Assert.Equal("qcode-pdf did not answer before the timeout.", error.Message);
    }

    // Una cancelación del llamador no se traga: sigue siendo cancelación, no un 502.
    [Fact]
    public async Task ACallerCancellationIsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var client = ClientOver(QCodePdfStubHandler.Hanging());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.RenderAsync(RequestFor(), cts.Token));
    }

    [Fact]
    public async Task AnEmptyBodyIsAnUpstreamFailure()
    {
        var client = ClientOver(QCodePdfStubHandler.Responding(HttpStatusCode.OK, []));

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() => client.RenderAsync(RequestFor(), Ct));

        Assert.Equal(FailureCode, error.Code);
        Assert.Equal("qcode-pdf returned an empty document.", error.Message);
    }

    // El render es idempotente, pero un reintento tras un tiempo agotado duplica la espera de quien mira la pantalla (spec 2026-12-11, D-4).
    [Fact]
    public async Task AServerErrorIsNotRetried()
    {
        var handler = QCodePdfStubHandler.Responding(HttpStatusCode.ServiceUnavailable);
        var client = ClientOver(handler);

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() => client.RenderAsync(RequestFor(), Ct));

        Assert.Equal("qcode-pdf responded 503.", error.Message);
        Assert.Equal(1, handler.Calls);
    }

    // La clave viaja en X-Api-Key: un 3xx no debe llevarla a otro host.
    [Fact]
    public void ThePrimaryHandlerDoesNotFollowRedirects()
    {
        using var handler = QCodePdfClient.CreatePrimaryHandler();

        Assert.False(handler.AllowAutoRedirect);
    }

    // El tope lo pone cada llamada (cada módulo tiene el suyo): el cliente nombrado no impone uno.
    [Fact]
    public void TheNamedClientLeavesTheTimeoutToEachCall()
    {
        using var http = new HttpClient();

        QCodePdfClient.ConfigureClient(http);

        Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);
    }
}
