using System.Net;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Support.Application;
using Modules.Support.Domain;
using Modules.Support.Infrastructure.Pdf;
using Qep.Testing;

namespace Modules.Support.UnitTests;

/// <summary>
/// El adaptador de Soporte hacia <c>qcode-pdf</c> sólo arma la petición: plantilla, datos, nombre de archivo, logo como asset, destino
/// de <c>Support:Pdf</c> y el código de falla. El transporte y la política de error son los del cliente compartido (cubiertos en
/// <c>QCodePdfClientTests</c>); acá corre el cliente de verdad sobre un handler HTTP falso.
/// </summary>
public sealed class SupportPdfRendererTests
{
    private static readonly byte[] LogoBytes = [0x89, 0x50, 0x4E, 0x47];

    private static SupportFormalReplyDocument Document(SupportPdfLogo? logo) => new(
        new SupportLetterheadData("Verde SAS", "NIT", "900123456", "Calle 1 # 2-3", "Bogotá", "soporte@verde.co", "3001234567", logo),
        TicketNumber: "SUP-2026-0007",
        ReceivedOn: new DateOnly(2026, 11, 3),
        RespondedOn: new DateOnly(2026, 11, 10),
        TypeName: "Petición",
        TermIsLegal: true,
        RecipientName: "Laura Gómez",
        RecipientDocument: null,
        RecipientEmail: null,
        RecipientAddress: null,
        Anonymous: false,
        Subject: "Cobro duplicado",
        Description: "Descripción de prueba.",
        Decision: "Se reversa el cobro.",
        NextStep: null,
        SignerName: "Ana Pérez",
        SignerTitle: "Líder de soporte",
        Annexes: [],
        DateFormat: "dd/MM/yyyy");

    private static (SupportPdfRenderer Renderer, QCodePdfStubHandler Handler) NewRenderer(QCodePdfStubHandler handler) =>
        (new SupportPdfRenderer(
            new QCodePdfClient(new SingleClientFactory(handler), NullLogger<QCodePdfClient>.Instance),
            Options.Create(new SupportPdfOptions { BaseUrl = "https://pdf.support.test", ApiKey = "clave-de-soporte", TimeoutSeconds = 12 })), handler);

    [Fact]
    public async Task TheFormalReplyGoesToTheSupportTargetWithTheLogoAsAnAsset()
    {
        var (renderer, handler) = NewRenderer(QCodePdfStubHandler.Returning([0x25, 0x50, 0x44, 0x46]));

        var pdf = await renderer.RenderAsync(
            Document(new SupportPdfLogo("logo.png", LogoBytes)), TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 0x25, 0x50, 0x44, 0x46 }, pdf);
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://pdf.support.test/pdf", sent.Uri?.ToString());
        Assert.Equal("clave-de-soporte", sent.ApiKey);
        var body = sent.Json();
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("source").GetString()), "la plantilla viaja entera en cada request");
        Assert.Equal("Respuesta-SUP-2026-0007.pdf", body.GetProperty("filename").GetString());
        Assert.Equal("SUP-2026-0007", body.GetProperty("data").GetProperty("ticketNumber").GetString());
        Assert.Equal(Convert.ToBase64String(LogoBytes), body.GetProperty("assets").GetProperty("logo.png").GetString());
    }

    [Fact]
    public async Task WithoutALogoTheRequestHasNoAssets()
    {
        var (renderer, handler) = NewRenderer(QCodePdfStubHandler.Returning());

        await renderer.RenderAsync(Document(null), TestContext.Current.CancellationToken);

        Assert.False(handler.Last.Json().TryGetProperty("assets", out _));
    }

    [Fact]
    public async Task ARejectionIsAnUpstreamFailureWithTheReplyCode()
    {
        var (renderer, _) = NewRenderer(QCodePdfStubHandler.Responding(HttpStatusCode.BadRequest, "typst error"));

        var error = await Assert.ThrowsAsync<UpstreamServiceException>(
            () => renderer.RenderAsync(Document(null), TestContext.Current.CancellationToken));

        Assert.Equal(SupportErrorCodes.ReplyDocumentRenderFailed, error.Code);
        Assert.Equal("qcode-pdf responded 400.", error.Message);
    }
}
