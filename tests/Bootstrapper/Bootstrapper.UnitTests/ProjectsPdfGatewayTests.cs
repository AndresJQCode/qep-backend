using System.Net;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Quotations.Infrastructure;
using Qep.Testing;

namespace Bootstrapper.UnitTests;

/// <summary>
/// La salida de Proyectos hacia <c>qcode-pdf</c> (tarjeta 660). El transporte y la política de error son los del cliente compartido
/// (<c>QCodePdfClientTests</c>); aquí se prueba lo propio: el destino sale de <c>Quotations:Pdf</c>, el logo viaja como archivo y una falla
/// llega como 502 con <c>projects.pre_invoice.pdf_render_failed</c>.
/// </summary>
public sealed class ProjectsPdfGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ProjectsPdfGateway GatewayOver(QCodePdfStubHandler handler) =>
        new(
            new QCodePdfClient(new SingleClientFactory(handler), NullLogger<QCodePdfClient>.Instance),
            Options.Create(new QuotationsOptions { Pdf = new PdfOptions { BaseUrl = "https://pdf.test/", ApiKey = "clave-de-quotations" } }));

    private static Task<byte[]> RenderAsync(ProjectsPdfGateway gateway, ProjectsPdfLogo? logo) =>
        gateway.RenderAsync("#let x = 1", new { Number = "7" }, "Prefactura-7.pdf", logo, Ct);

    [Fact]
    public async Task ThePreInvoiceGoesToTheQuotationsPdfTargetWithItsKey()
    {
        var handler = QCodePdfStubHandler.Returning([1, 2, 3]);

        var pdf = await RenderAsync(GatewayOver(handler), new ProjectsPdfLogo("logo.png", [9, 8]));
        await RenderAsync(GatewayOver(handler), logo: null);

        Assert.Equal(new byte[] { 1, 2, 3 }, pdf);
        var sent = handler.Requests[0];
        Assert.Equal("https://pdf.test/pdf", sent.Uri?.ToString());
        Assert.Equal("clave-de-quotations", sent.ApiKey);
        var body = sent.Json();
        Assert.Equal("#let x = 1", body.GetProperty("source").GetString());
        Assert.Equal("Prefactura-7.pdf", body.GetProperty("filename").GetString());
        Assert.Equal("7", body.GetProperty("data").GetProperty("number").GetString());
        Assert.Equal(new byte[] { 9, 8 }, body.GetProperty("assets").GetProperty("logo.png").GetBytesFromBase64());
        Assert.False(handler.Requests[1].Json().TryGetProperty("assets", out _), "sin logo no viajan archivos");
    }

    // El cuerpo del 400 puede repetir datos del cliente: no llega al error.
    [Fact]
    public async Task ARejectionIsAnUpstreamFailureWithThePreInvoiceCode()
    {
        var gateway = GatewayOver(QCodePdfStubHandler.Responding(HttpStatusCode.BadRequest, "typst error"));

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() => RenderAsync(gateway, logo: null));

        Assert.Equal(ProjectsErrorCodes.PreInvoicePdfRenderFailed, error.Code);
        Assert.Equal("qcode-pdf responded 400.", error.Message);
    }
}
