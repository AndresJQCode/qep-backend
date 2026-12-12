using System.Net;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Quotations.Infrastructure;
using Modules.Wms.Domain;
using Qep.Testing;

namespace Bootstrapper.UnitTests;

/// <summary>
/// La salida de Bodegas hacia <c>qcode-pdf</c>. El transporte y la política de error son los del cliente compartido
/// (<c>QCodePdfClientTests</c> los cubre); lo que se prueba acá es lo propio de Bodegas: el destino sale de <c>Quotations:Pdf</c>, la
/// etiqueta no lleva logo, y una falla del servicio llega como 502 con el código <c>wms.label.render_failed</c>.
/// </summary>
public sealed class WmsPdfGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WmsPdfGateway GatewayOver(QCodePdfStubHandler handler) =>
        new(
            new QCodePdfClient(new SingleClientFactory(handler), NullLogger<QCodePdfClient>.Instance),
            Options.Create(new QuotationsOptions { Pdf = new PdfOptions { BaseUrl = "https://pdf.test/", ApiKey = "clave-de-quotations" } }));

    private static Task<byte[]> RenderAsync(WmsPdfGateway gateway) =>
        gateway.RenderAsync("#let x = 1", new { WarehouseCode = "BOG" }, "etiquetas.pdf", Ct);

    [Fact]
    public async Task TheLabelsGoToTheQuotationsPdfTargetWithItsKey()
    {
        var handler = QCodePdfStubHandler.Returning([1, 2, 3]);

        var pdf = await RenderAsync(GatewayOver(handler));

        Assert.Equal(new byte[] { 1, 2, 3 }, pdf);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://pdf.test/pdf", sent.Uri?.ToString());
        Assert.Equal("clave-de-quotations", sent.ApiKey);
        var body = sent.Json();
        Assert.Equal("#let x = 1", body.GetProperty("source").GetString());
        Assert.Equal("etiquetas.pdf", body.GetProperty("filename").GetString());
        Assert.Equal("BOG", body.GetProperty("data").GetProperty("warehouseCode").GetString());
        Assert.False(body.TryGetProperty("assets", out _), "una etiqueta no lleva logo");
    }

    // El cuerpo del 400 puede repetir los datos de la etiqueta (cliente, proveedor, números de orden): no llega al error.
    [Fact]
    public async Task ARejectionIsAnUpstreamFailureWithTheLabelCode()
    {
        var gateway = GatewayOver(QCodePdfStubHandler.Responding(HttpStatusCode.BadRequest, "typst error"));

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(() => RenderAsync(gateway));

        Assert.Equal(WmsErrorCodes.LabelRenderFailed, error.Code);
        Assert.Equal("qcode-pdf responded 400.", error.Message);
        Assert.DoesNotContain("typst error", error.Message);
    }
}
