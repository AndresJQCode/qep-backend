using System.Net;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Modules.Purchases.Infrastructure.Pdf;
using Qep.Testing;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// El adaptador de Compras hacia <c>qcode-pdf</c> sólo arma la petición: plantilla, datos, nombre <c>&lt;número&gt;.pdf</c>, destino de
/// <c>Purchases:Pdf</c> y el código de falla. El transporte y la política de error son los del cliente compartido; acá corre el cliente
/// de verdad sobre un handler HTTP falso.
/// </summary>
public sealed class PurchaseOrderPdfRendererTests
{
    private static readonly PurchaseOrderPdfDocument Document = new(
        "Verde SAS", "OC-2026-0007", "Enviada", "17/11/2026", "Proveedor Uno", "NIT 900123456", "COP", null,
        [], "$ 0", "$ 0", "$ 0", ShowsConfirmedValues: false);

    private static (PurchaseOrderPdfRenderer Renderer, QCodePdfStubHandler Handler) NewRenderer(QCodePdfStubHandler handler) =>
        (new PurchaseOrderPdfRenderer(
            new QCodePdfClient(new SingleClientFactory(handler), NullLogger<QCodePdfClient>.Instance),
            Options.Create(new PurchasesPdfOptions { BaseUrl = "https://pdf.purchases.test", ApiKey = "clave-de-compras", TimeoutSeconds = 12 })), handler);

    [Fact]
    public async Task ThePurchaseOrderGoesToThePurchasesTarget()
    {
        var (renderer, handler) = NewRenderer(QCodePdfStubHandler.Returning([0x25, 0x50, 0x44, 0x46]));

        var pdf = await renderer.RenderAsync(Document, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 0x25, 0x50, 0x44, 0x46 }, pdf);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://pdf.purchases.test/pdf", sent.Uri?.ToString());
        Assert.Equal("clave-de-compras", sent.ApiKey);
        var body = sent.Json();
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("source").GetString()), "la plantilla viaja entera en cada request");
        Assert.Equal("OC-2026-0007.pdf", body.GetProperty("filename").GetString());
        Assert.Equal("OC-2026-0007", body.GetProperty("data").GetProperty("number").GetString());
        Assert.False(body.TryGetProperty("assets", out _), "la orden no lleva logo");
    }

    [Fact]
    public async Task ARejectionIsAnUpstreamFailureWithThePurchasesCode()
    {
        var (renderer, _) = NewRenderer(QCodePdfStubHandler.Responding(HttpStatusCode.BadRequest, "typst error"));

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => renderer.RenderAsync(Document, TestContext.Current.CancellationToken));

        Assert.Equal(PurchasesErrorCodes.PdfRenderFailed, error.Code);
        Assert.Equal("qcode-pdf responded 400.", error.Message);
    }
}
