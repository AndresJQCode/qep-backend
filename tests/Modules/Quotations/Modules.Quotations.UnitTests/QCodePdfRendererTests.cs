using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure;
using Modules.Quotations.Infrastructure.Pdf;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// `qcode-pdf` es un servicio genérico: no conoce la cotización. El markup Typst viaja entero
/// en cada request y los datos van aparte, así que lo que estas pruebas cuidan es el contrato
/// con ese servicio — que el documento llegue como `data`, que la key viaje, y que un markup
/// que no compila se convierta en un error de dominio y no en un PDF vacío.
/// </summary>
public sealed class QCodePdfRendererTests
{
    private static readonly QuotationPdfDocument Document = new(
        QuotationNumber: "QUO-2026-0002",
        IssuedOn: new DateOnly(2026, 9, 6),
        ValidUntil: new DateOnly(2026, 9, 30),
        CustomerName: "Comercializadora del Norte S.A.S.",
        CustomerCuc: "CUC-0042",
        CustomerContact: "3001234567 · compras@ejemplo.co",
        CustomerLocation: "Calle 100 #15-20, Bogotá",
        Billing: new QuotationPdfParty(true, "", "", ""),
        Shipping: new QuotationPdfParty(true, "", "", ""),
        IsStorePickup: false,
        AdvisorLabel: "Ana Pérez",
        Currency: "COP",
        Symbol: "$",
        Decimals: 0,
        BillingAccount: null,
        PaymentMethod: "Transferencia",
        Items:
        [
            new QuotationPdfLine("Tornillo hexagonal 3/8", 100m, 1500m, 0m, 1500m, 150000m),
        ],
        Subtotal: 126050.42m,
        DiscountAmount: 0m,
        TaxPercentage: 19m,
        TaxAmount: 23949.58m,
        Total: 150000m,
        RetentionAmount: 0m,
        Withholdings: [],
        NetTotal: 150000m,
        CustomerVatSurplus: false,
        Logo: null);

    [Fact]
    public async Task RenderReturnsThePdfBytesTheServiceProduces()
    {
        var (renderer, _) = NewRenderer(pdf: [0x25, 0x50, 0x44, 0x46]);

        var pdf = await renderer.RenderAsync(Document, TestContext.Current.CancellationToken);

        Assert.Equal([0x25, 0x50, 0x44, 0x46], pdf);
    }

    [Fact]
    public async Task RenderSendsTheDocumentAsDataAndTheTemplateAsSource()
    {
        var (renderer, capture) = NewRenderer();

        await renderer.RenderAsync(Document, TestContext.Current.CancellationToken);

        var body = capture.Body();
        Assert.False(
            string.IsNullOrWhiteSpace(body.GetProperty("source").GetString()),
            "el markup Typst tiene que viajar en cada request: el servicio no guarda plantillas");
        Assert.Equal(
            "QUO-2026-0002",
            body.GetProperty("data").GetProperty("quotationNumber").GetString());
    }

    [Fact]
    public async Task RenderAuthenticatesWithTheConfiguredApiKey()
    {
        var (renderer, capture) = NewRenderer();

        await renderer.RenderAsync(Document, TestContext.Current.CancellationToken);

        Assert.Equal("clave-de-prueba", capture.ApiKey);
    }

    // El servicio responde 400 con { error, details } cuando el markup no compila. Sin esto el
    // caso de uso seguiria adelante con un PDF vacio y el cliente recibiria un adjunto roto.
    [Fact]
    public async Task RenderSurfacesACompileErrorAsADomainError()
    {
        var (renderer, _) = NewRenderer(
            status: HttpStatusCode.BadRequest,
            responseBody: """{"error":"Error compilando documento Typst","details":"unknown variable"}""");

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            renderer.RenderAsync(Document, TestContext.Current.CancellationToken));

        Assert.Equal("quotation.pdf.render_failed", error.Code);
        Assert.DoesNotContain("unknown variable", error.Message);
        Assert.Contains("400", error.Message);
    }

    // Red caída: el mensaje de transporte trae el host interno de qcode-pdf y no viaja al cliente; sigue siendo el 422 de
    // render_failed y no un 500.
    [Fact]
    public async Task RenderTurnsANetworkFailureIntoARenderFailedDomainError()
    {
        var (renderer, _) = NewRenderer(failure: new HttpRequestException(
            "No connection could be made because the target machine actively refused it. (pdf.internal.svc:8080)"));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            renderer.RenderAsync(Document, TestContext.Current.CancellationToken));

        Assert.Equal("quotation.pdf.render_failed", error.Code);
        Assert.DoesNotContain("pdf.internal.svc", error.Message);
    }

    // HttpClient reporta su Timeout como TaskCanceledException aunque el token del llamador siga vivo.
    [Fact]
    public async Task RenderTurnsATimeoutIntoARenderFailedDomainError()
    {
        var (renderer, _) = NewRenderer(failure: new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            renderer.RenderAsync(Document, TestContext.Current.CancellationToken));

        Assert.Equal("quotation.pdf.render_failed", error.Code);
    }

    // Una cancelación del llamador no se traga: sigue siendo cancelación.
    [Fact]
    public async Task RenderLetsACallerCancellationThrough()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var (renderer, _) = NewRenderer(failure: new TaskCanceledException("canceled by the caller"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.RenderAsync(Document, cts.Token));
    }

    // El NIT de la parte viaja como campo propio del documento: la plantilla lo imprime con su
    // rotulo, y pegado al contacto se partiria por el separador " · ".
    [Fact]
    public async Task RenderSendsThePartyTaxIdAsItsOwnField()
    {
        var (renderer, capture) = NewRenderer();
        var document = Document with
        {
            Billing = new QuotationPdfParty(false, "Consumidor final", "", "", "222222222222"),
        };

        await renderer.RenderAsync(document, TestContext.Current.CancellationToken);

        var billing = capture.Body().GetProperty("data").GetProperty("billing");
        Assert.Equal("222222222222", billing.GetProperty("taxId").GetString());
        Assert.Equal(string.Empty, billing.GetProperty("contact").GetString());
    }

    // El logo viaja como asset con el mismo nombre que data.logo.fileName (contrato de
    // qcode-pdf: README.md:32, Services/TypstService.cs:106-129).
    [Fact]
    public async Task RenderSendsTheLogoAsAnAssetAndNamesItInData()
    {
        var (renderer, capture) = NewRenderer();
        var logoBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var document = Document with { Logo = new QuotationPdfLogo("logo.png", logoBytes) };

        await renderer.RenderAsync(document, TestContext.Current.CancellationToken);

        var body = capture.Body();
        Assert.Equal(
            Convert.ToBase64String(logoBytes),
            body.GetProperty("assets").GetProperty("logo.png").GetString());
        Assert.Equal(
            "logo.png",
            body.GetProperty("data").GetProperty("logo").GetProperty("fileName").GetString());
    }

    // Un tenant sin logo no cambia la forma del request de hoy: sin la propiedad assets, y
    // data.logo en null.
    [Fact]
    public async Task RenderOmitsAssetsWithoutLogo()
    {
        var (renderer, capture) = NewRenderer();

        await renderer.RenderAsync(Document, TestContext.Current.CancellationToken);

        var body = capture.Body();
        Assert.False(body.TryGetProperty("assets", out _));
        Assert.Equal(
            JsonValueKind.Null, body.GetProperty("data").GetProperty("logo").ValueKind);
    }

    // [JsonIgnore] en QuotationPdfLogo.Content: los bytes viajan sólo en assets, nunca
    // duplicados en base64 dentro de data.
    [Fact]
    public async Task RenderDoesNotPutTheLogoBytesInData()
    {
        var (renderer, capture) = NewRenderer();
        var document = Document with
        {
            Logo = new QuotationPdfLogo("logo.png", [0x89, 0x50, 0x4E, 0x47]),
        };

        await renderer.RenderAsync(document, TestContext.Current.CancellationToken);

        var logo = capture.Body().GetProperty("data").GetProperty("logo");
        Assert.False(logo.TryGetProperty("content", out _));
    }

    // Un solo layout para cotización y pedido (owner): lo que distingue al pedido es `data.kind`, que
    // la plantilla compara por nombre, y el archivo que lo nombra.
    [Fact]
    public async Task RenderNamesAnOrderAfterTheOrder()
    {
        var (renderer, capture) = NewRenderer();

        await renderer.RenderAsync(
            Document with { QuotationNumber = "PED-2026-0007", ValidUntil = null, Kind = QuotationPdfKind.Order },
            TestContext.Current.CancellationToken);

        var body = capture.Body();
        Assert.Equal("Pedido-PED-2026-0007.pdf", body.GetProperty("filename").GetString());
        Assert.Equal("Order", body.GetProperty("data").GetProperty("kind").GetString());
    }

    // La cotización no cambia: mismo nombre de archivo, y `kind` viaja como texto.
    [Fact]
    public async Task RenderKeepsTheQuotationFileName()
    {
        var (renderer, capture) = NewRenderer();

        await renderer.RenderAsync(Document, TestContext.Current.CancellationToken);

        var body = capture.Body();
        Assert.Equal("Cotizacion-QUO-2026-0002.pdf", body.GetProperty("filename").GetString());
        Assert.Equal("Quotation", body.GetProperty("data").GetProperty("kind").GetString());
    }

    private static (IQuotationPdfRenderer Renderer, RequestCapture Capture) NewRenderer(
        byte[]? pdf = null,
        HttpStatusCode status = HttpStatusCode.OK,
        string? responseBody = null,
        Exception? failure = null)
    {
        var capture = new RequestCapture();
        var options = Options.Create(new QuotationsOptions
        {
            Pdf = new PdfOptions
            {
                BaseUrl = "https://qcode-pdf.qcode.co",
                ApiKey = "clave-de-prueba",
            },
        });

        return (
            new QCodePdfRenderer(
                new HttpClient(new CapturingHandler(capture, status, pdf ?? [0x25], responseBody, failure)),
                options,
                NullLogger<QCodePdfRenderer>.Instance),
            capture);
    }

    private sealed class RequestCapture
    {
        public string Json { get; set; } = "{}";

        public string? ApiKey { get; set; }

        public JsonElement Body() => JsonDocument.Parse(Json).RootElement;
    }

    private sealed class CapturingHandler(
        RequestCapture capture, HttpStatusCode status, byte[] pdf, string? responseBody, Exception? failure)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (failure is not null)
            {
                throw failure;
            }

            capture.Json = request.Content is null
                ? "{}"
                : await request.Content.ReadAsStringAsync(cancellationToken);
            capture.ApiKey = request.Headers.TryGetValues("X-Api-Key", out var values)
                ? values.FirstOrDefault()
                : null;

            return new HttpResponseMessage(status)
            {
                Content = responseBody is null
                    ? new ByteArrayContent(pdf)
                    : new StringContent(responseBody),
            };
        }
    }
}
