using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Quotations.Infrastructure;
using Modules.Wms.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// La salida de Bodegas hacia <c>qcode-pdf</c>. Lo que se prueba es la promesa de <c>IWmsPdfGateway</c>: cualquier falla del
/// servicio llega como 422 <c>wms.label.render_failed</c> y no como un 500 sin explicación.
/// </summary>
public sealed class WmsPdfGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class CapturingLogger : ILogger<WmsPdfGateway>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static WmsPdfGateway GatewayFor(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond, ILogger<WmsPdfGateway>? logger = null) =>
        new(
            new HttpClient(new FakeHandler(respond)),
            Options.Create(new QuotationsOptions { Pdf = new PdfOptions { BaseUrl = "https://pdf.test", ApiKey = "key" } }),
            logger ?? NullLogger<WmsPdfGateway>.Instance);

    private static Task<byte[]> RenderAsync(WmsPdfGateway gateway, CancellationToken ct) =>
        gateway.RenderAsync("#let x = 1", new { labels = Array.Empty<string>() }, "etiquetas.pdf", ct);

    [Fact]
    public async Task ANetworkFailureIsARenderFailedDomainError()
    {
        var gateway = GatewayFor((_, _) => throw new HttpRequestException("connection refused"));

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => RenderAsync(gateway, Ct));

        Assert.Equal(WmsErrorCodes.LabelRenderFailed, error.Code);
    }

    // El mensaje de transporte trae el host y el puerto internos de qcode-pdf: no viaja al cliente.
    [Fact]
    public async Task ANetworkFailureDoesNotCarryTheTransportMessage()
    {
        var gateway = GatewayFor((_, _) => throw new HttpRequestException(
            "No connection could be made because the target machine actively refused it. (pdf.internal.svc:8080)"));

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => RenderAsync(gateway, Ct));

        Assert.Equal(WmsErrorCodes.LabelRenderFailed, error.Code);
        Assert.DoesNotContain("pdf.internal.svc", error.Message);
    }

    [Fact]
    public async Task ATimeoutIsARenderFailedDomainError()
    {
        // HttpClient reporta su Timeout como TaskCanceledException aunque el token del llamador siga vivo.
        var gateway = GatewayFor((_, _) => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => RenderAsync(gateway, Ct));

        Assert.Equal(WmsErrorCodes.LabelRenderFailed, error.Code);
    }

    [Fact]
    public async Task ACancellationRequestedByTheCallerIsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var gateway = GatewayFor((_, token) => Task.FromCanceled<HttpResponseMessage>(token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RenderAsync(gateway, cts.Token));
    }

    [Fact]
    public async Task ANonSuccessStatusIsARenderFailedDomainError()
    {
        var gateway = GatewayFor((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("typst error") }));

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => RenderAsync(gateway, Ct));

        Assert.Equal(WmsErrorCodes.LabelRenderFailed, error.Code);
        Assert.DoesNotContain("typst error", error.Message);
        Assert.Contains("400", error.Message);
    }

    // El cuerpo del 400 puede repetir los datos de la etiqueta (cliente, proveedor, números de orden): no va a la excepción ni al log.
    [Fact]
    public async Task ARejectionLogsTheStatusButNotTheBody()
    {
        var logger = new CapturingLogger();
        var gateway = GatewayFor(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("typst error") }),
            logger);

        await Assert.ThrowsAsync<WmsDomainException>(() => RenderAsync(gateway, Ct));

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("400", entry.Message);
        Assert.DoesNotContain("typst error", entry.Message);
    }

    [Fact]
    public async Task ASuccessfulResponseReturnsItsBytes()
    {
        var gateway = GatewayFor((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }));

        Assert.Equal(new byte[] { 1, 2, 3 }, await RenderAsync(gateway, Ct));
    }
}
