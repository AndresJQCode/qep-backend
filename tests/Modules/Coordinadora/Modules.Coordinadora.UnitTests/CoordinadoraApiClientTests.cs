using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Coordinadora.Application;
using Modules.Coordinadora.Domain;
using Modules.Coordinadora.Infrastructure.Api;

namespace Modules.Coordinadora.UnitTests;

/// <summary>
/// Spec 2026-11-21 §3: el cliente de Coordinadora contra un handler falso; ninguna prueba llama a Coordinadora. El AGS por JSON-RPC con las
/// credenciales dentro de <c>p</c>; las guías por JSON-RPC 2.0 con <c>id_cliente</c> numérico, <c>usuario</c> y la clave en SHA-256; un <c>error</c> es
/// un rechazo con su mensaje; 5xx sin error, timeout y red, transitorios; el PDF del rótulo sale de <c>pdf_rotulo</c> (V-2 resuelta).
/// </summary>
public sealed class CoordinadoraApiClientTests : IDisposable
{
    private const string ApiKey = "coordinadora-apikey-SENTINEL";
    private const string ApiPassword = "coordinadora-clave-SENTINEL";
    private const string GuidesPassword = "secreto-guias";

    private static readonly CoordinadoraCredentials Credentials = new(
        Guid.Parse("0193c0de-0009-7000-8000-000000000009"), "800123456", ApiKey, ApiPassword, "777", "usuario.guias", GuidesPassword);

    private static readonly byte[] PdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4 fake");
    private static readonly string PdfBase64 = Convert.ToBase64String(PdfBytes);

    private readonly CoordinadoraHttpStub _api = new();
    private readonly CapturingLogger _log = new();
    private readonly CoordinadoraApiClient _client;

    public CoordinadoraApiClientTests()
    {
        _client = new CoordinadoraApiClient(
            new HttpClient(_api, disposeHandler: false),
            Options.Create(new CoordinadoraOptions
            {
                AgsUrl = "https://ags.test/ags/1.5/server.php",
                GuidesUrl = "https://guias.test/ws/guias/1.6/server.php",
            }),
            _log);
    }

    public void Dispose() => _api.Dispose();

    // --- Cotizador ---

    [Fact]
    public async Task TheQuoteGoesByJsonRpcWithTheCredentialsInsideP()
    {
        _api.On("/ags/1.5/server.php", HttpStatusCode.OK, """{"jsonrpc":"2.0","result":{"flete_fijo":"8000","flete_variable":"2500.50","flete_total":"10500.50"},"id":1}""");

        var outcome = await _client.QuoteAsync(Credentials, new CoordinadoraQuoteRequest("""{"origen":"05001000","destino":"11001000","valoracion":"90000"}"""), TestContext.Current.CancellationToken);

        var quoted = Assert.IsType<CoordinadoraQuoteOutcome.Quoted>(outcome);
        Assert.Equal(10500.50m, quoted.FreightTotal);
        Assert.Contains("\"flete_fijo\"", quoted.ResultJson, StringComparison.Ordinal);
        var request = Assert.Single(_api.Requests);
        Assert.Equal("https://ags.test/ags/1.5/server.php", request.Uri);
        Assert.StartsWith("application/json", request.ContentType, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal("Cotizador.cotizar", body.RootElement.GetProperty("method").GetString());
        var p = body.RootElement.GetProperty("params").GetProperty("p");
        Assert.Equal(("800123456", ApiKey, ApiPassword), (p.GetProperty("nit").GetString(), p.GetProperty("apikey").GetString(), p.GetProperty("clave").GetString()));
        Assert.Equal("05001000", p.GetProperty("origen").GetString());
    }

    [Fact]
    public async Task AJsonRpcErrorIsARejection()
    {
        _api.On("/ags/1.5/server.php", HttpStatusCode.OK, """{"jsonrpc":"2.0","error":{"code":-32000,"message":"apikey invalida"},"id":1}""");

        var outcome = await _client.QuoteAsync(Credentials, new CoordinadoraQuoteRequest("{}"), TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraQuoteOutcome.Rejected>(outcome);
        Assert.Equal(("-32000", "apikey invalida"), (rejected.Code, rejected.Message));
    }

    // El AGS podría repetir los parámetros que recibió: ni el código ni el mensaje pueden salir del cliente con una credencial.
    [Theory]
    [InlineData("""{"error":{"code":"Ana Gomez","message":"clave coordinadora-clave-SENTINEL y apikey coordinadora-apikey-SENTINEL no validos"}}""")]
    [InlineData("""{"result":{"error":{"code":"Ana Gomez","message":"clave coordinadora-clave-SENTINEL y apikey coordinadora-apikey-SENTINEL no validos"}}}""")]
    public async Task AQuoteRejectionComesWithASafeCodeAndAMessageWithoutCredentials(string answer)
    {
        _api.On("/ags/1.5/server.php", HttpStatusCode.OK, answer);

        var outcome = await _client.QuoteAsync(Credentials, new CoordinadoraQuoteRequest("{}"), TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraQuoteOutcome.Rejected>(outcome);
        Assert.Equal(("error", "clave *** y apikey *** no validos"), (rejected.Code, rejected.Message));
    }

    // Un error sin message no se vuelca: su data podría ecoar los parámetros, apikey y clave incluidas, y el mensaje llega al 422.
    [Fact]
    public async Task AJsonRpcErrorWithoutMessageNeverEchoesTheRequest()
    {
        var body = "{\"jsonrpc\":\"2.0\",\"error\":{\"code\":13,\"data\":{\"p\":{\"apikey\":\"" + ApiKey + "\",\"clave\":\"" + ApiPassword + "\"}}},\"id\":1}";
        _api.On("/ags/1.5/server.php", HttpStatusCode.OK, body);

        var outcome = await _client.QuoteAsync(Credentials, new CoordinadoraQuoteRequest("{}"), TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraQuoteOutcome.Rejected>(outcome);
        Assert.Equal(("13", "error"), (rejected.Code, rejected.Message));
        Assert.DoesNotContain(ApiKey, rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AResultThatCarriesAnErrorIsARejectionToo()
    {
        _api.On("/ags/1.5/server.php", HttpStatusCode.OK, """{"jsonrpc":"2.0","result":{"error":{"code":"13","message":"Ciudad destino no existe"}},"id":1}""");

        var outcome = await _client.QuoteAsync(Credentials, new CoordinadoraQuoteRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal("13", Assert.IsType<CoordinadoraQuoteOutcome.Rejected>(outcome).Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "http_500")]
    [InlineData(HttpStatusCode.Found, "http_302")]
    public async Task AServerErrorOrARedirectOnTheQuoteIsTransient(HttpStatusCode status, string reason)
    {
        _api.On("/ags/1.5/server.php", status, "<html>down</html>");

        var outcome = await _client.QuoteAsync(Credentials, new CoordinadoraQuoteRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal(reason, Assert.IsType<CoordinadoraQuoteOutcome.Transient>(outcome).Reason);
    }

    [Fact]
    public async Task A200WithoutResultIsTransientNotQuoted()
    {
        _api.On("/ags/1.5/server.php", HttpStatusCode.OK, "<html>maintenance</html>");

        var outcome = await _client.QuoteAsync(Credentials, new CoordinadoraQuoteRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal("invalid_response", Assert.IsType<CoordinadoraQuoteOutcome.Transient>(outcome).Reason);
    }

    [Fact]
    public void TheFreightTotalIsReadFromAnObjectOrTheFirstElementOfAnArray()
    {
        Assert.Equal(1500m, CoordinadoraApiClient.FreightTotalOf(JsonDocument.Parse("""[{"total":1500}]""").RootElement));
        Assert.Equal(1500.5m, CoordinadoraApiClient.FreightTotalOf(JsonDocument.Parse("""{"flete_total":"1500.50"}""").RootElement));
        Assert.Null(CoordinadoraApiClient.FreightTotalOf(JsonDocument.Parse("""{"otro":1}""").RootElement));
    }

    // --- Guías ---

    private const string GuidesPath = "/ws/guias/1.6/server.php";

    private static string GuideAnswer(string? number = "12345678901", string? guidePdf = null, string? labelPdf = null) =>
        JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            result = new { codigo_remision = number, id_remision = 99, pdf_guia = guidePdf ?? "", pdf_rotulo = labelPdf ?? "", referencia = "PED-1", url_terceros = "" },
            error = (object?)null,
            id = 0,
        });

    [Fact]
    public async Task TheGuideGoesByJsonRpcWithTheCredentialsInsideParams()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, GuideAnswer(labelPdf: PdfBase64));
        var request = new CoordinadoraGuideRequest("""{"nombre_destinatario":"Pedro Pérez","valor_declarado":90000,"detalle":[{"ubl":"0","peso":"1.5"}],"recaudos":[],"atributos_retorno":{}}""");

        var outcome = await _client.CreateGuideAsync(Credentials, request, TestContext.Current.CancellationToken);

        Assert.IsType<CoordinadoraGuideOutcome.Created>(outcome);
        var sent = Assert.Single(_api.Requests);
        Assert.Equal("https://guias.test/ws/guias/1.6/server.php", sent.Uri);
        Assert.StartsWith("application/json", sent.ContentType, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(sent.Body!);
        var root = body.RootElement;
        Assert.Equal(("2.0", "Guias.generarGuia"), (root.GetProperty("jsonrpc").GetString(), root.GetProperty("method").GetString()));
        Assert.Equal(JsonValueKind.Number, root.GetProperty("id").ValueKind);
        Assert.Equal(0, root.GetProperty("id").GetInt32());
        var p = root.GetProperty("params");
        Assert.Equal(JsonValueKind.Number, p.GetProperty("id_cliente").ValueKind);
        Assert.Equal(777, p.GetProperty("id_cliente").GetInt64());
        Assert.Equal("usuario.guias", p.GetProperty("usuario").GetString());
        Assert.Equal(CoordinadoraApiClient.GuidesPasswordHash(GuidesPassword), p.GetProperty("clave").GetString());
        Assert.Equal("Pedro Pérez", p.GetProperty("nombre_destinatario").GetString());
        Assert.Equal(90000, p.GetProperty("valor_declarado").GetInt32());
        Assert.Equal("1.5", p.GetProperty("detalle")[0].GetProperty("peso").GetString());
        Assert.Equal(JsonValueKind.Array, p.GetProperty("recaudos").ValueKind);
        Assert.Equal(JsonValueKind.Object, p.GetProperty("atributos_retorno").ValueKind);
        Assert.DoesNotContain(GuidesPassword, sent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiKey, sent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Envelope", sent.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANonNumericClientIdIsRejectedWithoutCallingCoordinadora()
    {
        var outcome = await _client.CreateGuideAsync(
            Credentials with { ClientId = "abc" }, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome);
        Assert.Equal("client_id_invalid", rejected.Code);
        Assert.False(string.IsNullOrWhiteSpace(rejected.Message));
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task ACreatedGuideKeepsTheLabelPdfAndNotTheGuidePdf()
    {
        var guidePdf = Convert.ToBase64String(Encoding.ASCII.GetBytes("%PDF-1.4 guia"));
        _api.On(GuidesPath, HttpStatusCode.OK, GuideAnswer(guidePdf: guidePdf, labelPdf: PdfBase64));

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        var created = Assert.IsType<CoordinadoraGuideOutcome.Created>(outcome);
        Assert.Equal("12345678901", created.GuideNumber);
        Assert.Equal(PdfBytes, created.LabelPdf);
    }

    [Theory]
    [InlineData("")]
    [InlineData("esto-no-es-base64!")]
    public async Task AnEmptyOrUnreadableLabelPdfStillCreatesTheGuideWithoutALabel(string labelPdf)
    {
        _api.On(GuidesPath, HttpStatusCode.OK, GuideAnswer(guidePdf: PdfBase64, labelPdf: labelPdf));

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        var created = Assert.IsType<CoordinadoraGuideOutcome.Created>(outcome);
        Assert.Equal("12345678901", created.GuideNumber);
        Assert.Null(created.LabelPdf);
    }

    // CA-3: decodificar base64 no es comprobar que sea un PDF; un HTML de error no se guarda como rótulo.
    [Fact]
    public async Task ALabelPdfThatIsNotAPdfIsNotKept()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, GuideAnswer(labelPdf: "aG9sYSBtdW5kbw=="));

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        var created = Assert.IsType<CoordinadoraGuideOutcome.Created>(outcome);
        Assert.Equal("12345678901", created.GuideNumber);
        Assert.Null(created.LabelPdf);
    }

    // CA-5: un número que no se puede usar como nombre de archivo ni como número de /resolve no deja la guía Created: pudo crearse, y no se reenvía.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12 34")]
    [InlineData("../x")]
    [InlineData("guía")]
    [InlineData("1234567890123456789012345678901")]
    public async Task AGuideNumberThatCannotBeUsedLeavesTheGuideUnknown(string? number)
    {
        _api.On(GuidesPath, HttpStatusCode.OK, GuideAnswer(number));

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal("invalid_response", Assert.IsType<CoordinadoraGuideOutcome.Transient>(outcome).Reason);
        Assert.Single(_api.Requests);
        var entry = Assert.Single(_log.Entries);
        Assert.Contains("invalid_response", entry.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANumericGuideNumberIsReadAsText()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, """{"jsonrpc":"2.0","result":{"codigo_remision":12345678901,"pdf_rotulo":""},"error":null,"id":0}""");

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal("12345678901", Assert.IsType<CoordinadoraGuideOutcome.Created>(outcome).GuideNumber);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task AJsonRpcErrorOnCreateIsARejectionWithItsMessage(HttpStatusCode status)
    {
        _api.On(GuidesPath, status, """{"jsonrpc":"2.0","error":{"code":0,"message":"Ciudad de destino no valida"},"id":0}""");

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome);
        Assert.Equal(("0", "Ciudad de destino no valida"), (rejected.Code, rejected.Message));
        Assert.Single(_api.Requests);
    }

    // D-1 (spec 2026-12-17 deuda): un 5xx dice que el servidor falló, y pudo fallar después de crear la guía (y cobrarla). Con o sin `error`,
    // es «sin respuesta»: Unknown, el pedido queda retenido y nada se reenvía.
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"jsonrpc":"2.0","error":{"code":-32603,"message":"Internal error"},"id":0}""", "http_500")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"jsonrpc":"2.0","error":{"code":0,"message":"Ciudad de destino no valida"},"id":0}""", "http_503")]
    [InlineData(HttpStatusCode.BadGateway, """{"jsonrpc":"2.0","error":{"code":-32000},"id":0}""", "http_502")]
    public async Task AServerErrorWithAJsonRpcErrorOnCreateIsUnknownAndNothingIsResent(HttpStatusCode status, string answer, string reason)
    {
        _api.On(GuidesPath, status, answer);

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal(reason, Assert.IsType<CoordinadoraGuideOutcome.Transient>(outcome).Reason);
        Assert.Single(_api.Requests);
        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(reason, entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("rejected", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Ciudad", entry.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALabelServerErrorWithAJsonRpcErrorIsUnavailable()
    {
        _api.On(GuidesPath, HttpStatusCode.InternalServerError, """{"jsonrpc":"2.0","error":{"code":4,"message":"Guia no existe"},"id":777}""");

        var unavailable = await Assert.ThrowsAsync<ServiceUnavailableException>(
            () => _client.PrintLabelAsync(Credentials, "58", "1", TestContext.Current.CancellationToken));

        Assert.Equal(CoordinadoraErrorCodes.Unavailable, unavailable.Code);
    }

    // CA-2: el código externo llega a error_code, al DTO, a la auditoría y al 422 del rótulo; sólo entra si es un identificador corto.
    [Theory]
    [InlineData("0", "0")]
    [InlineData("-32602", "-32602")]
    [InlineData("\"E_CIUDAD\"", "E_CIUDAD")]
    [InlineData("\"Pedro Perez 3189023450\"", "error")]
    [InlineData("\"abcdefghijklmnopqrstuvwxyzabcdefg\"", "error")]
    public async Task AnExternalErrorCodeIsKeptOnlyWhenItIsAShortIdentifier(string code, string expected)
    {
        _api.On(GuidesPath, HttpStatusCode.OK, "{\"jsonrpc\":\"2.0\",\"error\":{\"code\":" + code + ",\"message\":\"Ciudad de destino no valida\"},\"id\":0}");

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome).Code);
    }

    [Fact]
    public async Task ALabelRejectionNamesOnlyASafeCode()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, """{"jsonrpc":"2.0","error":{"code":"Pedro Perez","message":"Guia no existe"},"id":777}""");

        var rejected = await Assert.ThrowsAsync<CoordinadoraDomainException>(
            () => _client.PrintLabelAsync(Credentials, "58", "1", TestContext.Current.CancellationToken));

        Assert.Equal(CoordinadoraErrorCodes.CarrierRejected, rejected.Code);
        Assert.Contains("(error)", rejected.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Pedro", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AResultErrorOnCreateIsARejection()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, """{"jsonrpc":"2.0","result":{"error":true,"errorMessage":"Cuenta sin saldo"},"error":null,"id":0}""");

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome);
        Assert.Equal(("error", "Cuenta sin saldo"), (rejected.Code, rejected.Message));
    }

    [Fact]
    public async Task ARejectionMessageNeverCarriesTheCredentials()
    {
        var hash = CoordinadoraApiClient.GuidesPasswordHash(GuidesPassword);
        var message = $"Usuario usuario.guias invalido, clave {hash}, apikey {ApiKey}, {GuidesPassword} {new string('x', 300)}";
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = "2.0", error = new { code = 5, message }, id = 0 }));

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome);
        Assert.Contains("***", rejected.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("usuario.guias", rejected.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(hash, rejected.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiKey, rejected.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(GuidesPassword, rejected.Message, StringComparison.Ordinal);
        Assert.True(rejected.Message.Length <= CoordinadoraShipment.ErrorDetailMaxLength);
    }

    // CA-4: un usuario corto no puede dejar ilegible el mensaje: sólo se enmascara como palabra entera.
    [Fact]
    public async Task AShortGuidesUserIsMaskedOnlyAsAWholeWord()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = "2.0", error = new { code = 5, message = "Mañana no hay cupo para ana" }, id = 0 }));

        var outcome = await _client.CreateGuideAsync(Credentials with { GuidesUser = "ana" }, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal("Mañana no hay cupo para ***", Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome).Message);
    }

    // El punto y la arroba son borde de palabra: «ana.» y «ana@empresa.com» dejaban el usuario a la vista.
    [Theory]
    [InlineData("Usuario ana.", "Usuario ***.")]
    [InlineData("Usuario ana@empresa.com invalido", "Usuario ***@empresa.com invalido")]
    public async Task AGuidesUserNextToADotOrAnAtSignIsStillMasked(string message, string expected)
    {
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = "2.0", error = new { code = 5, message }, id = 0 }));

        var outcome = await _client.CreateGuideAsync(Credentials with { GuidesUser = "ana" }, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome).Message);
    }

    [Fact]
    public async Task TheUppercasePasswordHashIsMasked()
    {
        var upperHash = CoordinadoraApiClient.GuidesPasswordHash(GuidesPassword).ToUpperInvariant();
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = "2.0", error = new { code = 5, message = $"Clave invalida: {upperHash}" }, id = 0 }));

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal("Clave invalida: ***", Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome).Message);
    }

    [Fact]
    public async Task AJsonRpcErrorWithoutMessageOnCreateNeverEchoesTheRequest()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, "{\"jsonrpc\":\"2.0\",\"error\":{\"code\":13,\"data\":{\"params\":{\"clave\":\"" + ApiPassword + "\"}}},\"id\":0}");

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome);
        Assert.Equal(("13", string.Empty), (rejected.Code, rejected.Message));
    }

    // Sin clave de idempotencia, una falla sin respuesta no se reenvía ni libera el pedido: la guía queda Unknown. Una sola llamada.
    [Theory]
    [InlineData("network", 0, "", "network")]
    [InlineData("timeout", 0, "", "timeout")]
    [InlineData("body", 502, "<html>bad gateway</html>", "http_502")]
    [InlineData("body", 302, "", "http_302")]
    [InlineData("body", 403, "Forbidden by policy", "http_403")]
    [InlineData("body", 200, "<html>mantenimiento</html>", "invalid_response")]
    [InlineData("body", 200, "[1,2]", "invalid_response")]
    [InlineData("body", 200, "\"texto\"", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":"2.0","id":0}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":"2.0","result":"ok","error":null,"id":0}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":"2.0","result":{"id_remision":9},"error":null,"id":0}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":"2.0","result":{"codigo_remision":null},"error":null,"id":0}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":"2.0","result":{"codigo_remision":"  "},"error":null,"id":0}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":"2.0","result":{"codigo_remision":{"x":1}},"error":null,"id":0}""", "invalid_response")]
    [InlineData("body", 404, """{"jsonrpc":"2.0","result":null}""", "http_404")]
    public async Task AFailureWithoutAnswerOnCreateIsTransientAndNothingIsResent(string kind, int status, string body, string reason)
    {
        switch (kind)
        {
            case "network":
                _api.Throw(GuidesPath, new HttpRequestException("refused"));
                break;
            case "timeout":
                _api.Throw(GuidesPath, new TaskCanceledException("timed out", new TimeoutException()));
                break;
            default:
                _api.On(GuidesPath, (HttpStatusCode)status, body);
                break;
        }

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal(reason, Assert.IsType<CoordinadoraGuideOutcome.Transient>(outcome).Reason);
        Assert.Single(_api.Requests);
    }

    [Fact]
    public async Task ARejectionIsLoggedWithItsMessageAndWithoutSecretsOrBodies()
    {
        var hash = CoordinadoraApiClient.GuidesPasswordHash(GuidesPassword);
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = "2.0", error = new { code = 7, message = $"Ciudad invalida para {GuidesPassword} y {hash}" }, id = 0 }));
        var request = new CoordinadoraGuideRequest("""{"nombre_destinatario":"Nombre Secreto Destinatario","pdf":"JVBERi0xLjQ="}""");

        await _client.CreateGuideAsync(Credentials, request, TestContext.Current.CancellationToken);

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Guias.generarGuia", entry.Text, StringComparison.Ordinal);
        Assert.Contains(Credentials.ConnectionId.ToString(), entry.Text, StringComparison.Ordinal);
        Assert.Contains("code 7", entry.Text, StringComparison.Ordinal);
        // El mensaje libre del transportista no entra al log, sólo su longitud: puede repetir datos del destinatario.
        Assert.DoesNotContain("Ciudad invalida", entry.Text, StringComparison.Ordinal);
        Assert.Contains("length 30", entry.Text, StringComparison.Ordinal);
        AssertNoSecrets(entry.Text);
    }

    [Fact]
    public async Task ARejectionThatRepeatsTheRecipientNeverPutsItInTheLog()
    {
        var message = "Telefono 3189023450 invalido para Pedro Perez en Calle 40 20-40";
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = "2.0", error = new { code = "Pedro Perez 3189023450", message }, id = 0 }));

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        // errorDetail sí lleva el mensaje completo; el log no. El código externo no es un identificador corto: llega como `error`.
        var rejected = Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome);
        Assert.Equal(message, rejected.Message);
        Assert.Equal("error", rejected.Code);
        var entry = Assert.Single(_log.Entries);
        foreach (var piece in new[] { "3189023450", "Pedro", "Perez", "Calle 40", "invalido" })
        {
            Assert.DoesNotContain(piece, entry.Text, StringComparison.Ordinal);
        }

        Assert.Contains("code error", entry.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRejectionMessageHasNoControlCharacters()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = "2.0", error = new { code = 1, message = "Linea uno\r\nLinea\tdos\u0007" }, id = 0 }));

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal("Linea uno  Linea dos", Assert.IsType<CoordinadoraGuideOutcome.Rejected>(outcome).Message);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("invalid_response")]
    [InlineData("http_502")]
    public async Task AFailureWithoutAnswerIsLoggedWithItsReason(string reason)
    {
        switch (reason)
        {
            case "timeout":
                _api.Throw(GuidesPath, new TaskCanceledException("timed out", new TimeoutException()));
                break;
            case "invalid_response":
                _api.On(GuidesPath, HttpStatusCode.OK, "<html>ok</html>");
                break;
            default:
                _api.On(GuidesPath, HttpStatusCode.BadGateway, "<html>nombre Secreto</html>");
                break;
        }

        await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("""{"nombre_destinatario":"Nombre Secreto Destinatario"}"""), TestContext.Current.CancellationToken);

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Guias.generarGuia", entry.Text, StringComparison.Ordinal);
        Assert.Contains(Credentials.ConnectionId.ToString(), entry.Text, StringComparison.Ordinal);
        Assert.Contains(reason, entry.Text, StringComparison.Ordinal);
        AssertNoSecrets(entry.Text);
        Assert.DoesNotContain("<html>", entry.Text, StringComparison.Ordinal);
    }

    private static void AssertNoSecrets(string text)
    {
        foreach (var secret in new[] { GuidesPassword, CoordinadoraApiClient.GuidesPasswordHash(GuidesPassword), "usuario.guias", ApiKey, ApiPassword, "Nombre Secreto", "JVBERi0" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheLabelGoesByJsonRpcWithTheClientIdAsIdAndTheLabelId()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = "2.0", result = new { error = false, errorMessage = "", rotulos = PdfBase64, rotulosRd = "" }, error = (object?)null, id = 777 }));

        var pdf = await _client.PrintLabelAsync(Credentials, "58", "12345678901", TestContext.Current.CancellationToken);

        Assert.Equal(PdfBytes, pdf);
        var sent = Assert.Single(_api.Requests);
        Assert.Equal("https://guias.test/ws/guias/1.6/server.php", sent.Uri);
        Assert.StartsWith("application/json", sent.ContentType, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(sent.Body!);
        var root = body.RootElement;
        Assert.Equal(JsonValueKind.Number, root.GetProperty("id").ValueKind);
        Assert.Equal(777, root.GetProperty("id").GetInt64());
        Assert.Equal("Guias.imprimirRotulos", root.GetProperty("method").GetString());
        var p = root.GetProperty("params");
        Assert.Equal(JsonValueKind.String, p.GetProperty("id_rotulo").ValueKind);
        Assert.Equal("58", p.GetProperty("id_rotulo").GetString());
        var codes = p.GetProperty("codigos_remisiones");
        Assert.Equal("12345678901", Assert.Single(codes.EnumerateArray()).GetString());
        Assert.Equal("usuario.guias", p.GetProperty("usuario").GetString());
        Assert.Equal(CoordinadoraApiClient.GuidesPasswordHash(GuidesPassword), p.GetProperty("clave").GetString());
        Assert.DoesNotContain(GuidesPassword, sent.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","result":{"error":true,"errorMessage":"Guia no existe"},"error":null,"id":777}""")]
    [InlineData("""{"jsonrpc":"2.0","error":{"code":4,"message":"Guia no existe"},"id":777}""")]
    public async Task ALabelErrorIsCarrierRejectedAndItsTextStaysOutOfTheException(string answer)
    {
        _api.On(GuidesPath, HttpStatusCode.OK, answer);

        var rejected = await Assert.ThrowsAsync<CoordinadoraDomainException>(
            () => _client.PrintLabelAsync(Credentials, "58", "1", TestContext.Current.CancellationToken));

        Assert.Equal(CoordinadoraErrorCodes.CarrierRejected, rejected.Code);
        // El mensaje de la excepción llega al log y a platform.request_failures: el texto libre de Coordinadora no va ahí.
        Assert.DoesNotContain("Guia no existe", rejected.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200, """{"jsonrpc":"2.0","result":{"error":false,"rotulos":""},"error":null,"id":777}""")]
    [InlineData(200, """{"jsonrpc":"2.0","result":{"error":false,"rotulos":"no-es-base64!"},"error":null,"id":777}""")]
    [InlineData(200, """{"jsonrpc":"2.0","result":{"error":false,"rotulos":"PGh0bWw+ZXJyb3I8L2h0bWw+"},"error":null,"id":777}""")]
    [InlineData(200, "<html>mantenimiento</html>")]
    [InlineData(502, "<html>bad gateway</html>")]
    public async Task ALabelWithoutReadableRotulosIsUnavailable(int status, string answer)
    {
        _api.On(GuidesPath, (HttpStatusCode)status, answer);

        var unavailable = await Assert.ThrowsAsync<ServiceUnavailableException>(
            () => _client.PrintLabelAsync(Credentials, "58", "1", TestContext.Current.CancellationToken));

        Assert.Equal(CoordinadoraErrorCodes.Unavailable, unavailable.Code);
    }

    [Fact]
    public async Task ALabelWithoutAnAnswerIsUnavailable()
    {
        _api.Throw(GuidesPath, new HttpRequestException("refused"));

        var unavailable = await Assert.ThrowsAsync<ServiceUnavailableException>(
            () => _client.PrintLabelAsync(Credentials, "58", "1", TestContext.Current.CancellationToken));

        Assert.Equal(CoordinadoraErrorCodes.Unavailable, unavailable.Code);
    }

    [Fact]
    public async Task ALabelWithANonNumericClientIdIsAConnectionConflictWithoutCalling()
    {
        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => _client.PrintLabelAsync(Credentials with { ClientId = "abc" }, "58", "1", TestContext.Current.CancellationToken));

        Assert.Equal(CoordinadoraErrorCodes.ConnectionUnavailable, conflict.Code);
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task TrackingIsNotSentUntilItsContractExists()
    {
        var unavailable = await Assert.ThrowsAsync<ServiceUnavailableException>(
            () => _client.TrackAsync(Credentials, "12345678901", TestContext.Current.CancellationToken));

        Assert.Equal(CoordinadoraErrorCodes.Unavailable, unavailable.Code);
        Assert.Contains("V-5", unavailable.Message, StringComparison.Ordinal);
        Assert.Empty(_api.Requests);
    }

    // --- Anulación (contrato del owner, 2026-12-21): la única respuesta verificada es result: true ---

    [Fact]
    public async Task TheCancellationGoesByJsonRpcWithTheContractBody()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, """{"jsonrpc":2,"id":26200,"error":null,"result":true}""");

        var outcome = await _client.CancelGuideAsync(Credentials, " 73940115716 ", TestContext.Current.CancellationToken);

        Assert.IsType<CoordinadoraCancelOutcome.Cancelled>(outcome);
        var sent = Assert.Single(_api.Requests);
        Assert.Equal("https://guias.test/ws/guias/1.6/server.php", sent.Uri);
        Assert.StartsWith("application/json", sent.ContentType, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(sent.Body!);
        var root = body.RootElement;
        Assert.Equal(("2.0", "Guias.anularGuia"), (root.GetProperty("jsonrpc").GetString(), root.GetProperty("method").GetString()));
        Assert.Equal(JsonValueKind.Number, root.GetProperty("id").ValueKind);
        Assert.Equal(777, root.GetProperty("id").GetInt64());
        var p = root.GetProperty("params");
        Assert.Equal(["clave", "codigo_remision", "usuario"], p.EnumerateObject().Select(property => property.Name).Order().ToList());
        Assert.Equal(JsonValueKind.String, p.GetProperty("codigo_remision").ValueKind);
        Assert.Equal("73940115716", p.GetProperty("codigo_remision").GetString());
        Assert.Equal("usuario.guias", p.GetProperty("usuario").GetString());
        // SHA-256 en minúscula de "secreto-guias", calculado fuera del cliente.
        Assert.Equal("aa09ffe001b973f41266d1be07c966ece98e1fdffd603aff82770a6f2127808b", p.GetProperty("clave").GetString());
        Assert.DoesNotContain(GuidesPassword, sent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiKey, sent.Body, StringComparison.Ordinal);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task ACancellationWithANonNumericClientIdIsAConnectionConflictWithoutCalling()
    {
        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => _client.CancelGuideAsync(Credentials with { ClientId = "abc" }, "73940115716", TestContext.Current.CancellationToken));

        Assert.Equal(CoordinadoraErrorCodes.ConnectionUnavailable, conflict.Code);
        Assert.Empty(_api.Requests);
        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Guias.anularGuia", entry.Text, StringComparison.Ordinal);
        Assert.Contains("client_id_invalid", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("abc", entry.Text, StringComparison.Ordinal);
    }

    // El mensaje «Guia no anulable» es inventado para la prueba: Coordinadora no ha entregado sus respuestas de rechazo para anular.
    [Theory]
    [InlineData(HttpStatusCode.OK, """{"jsonrpc":2,"error":{"code":7,"message":"Guia no anulable"},"id":777}""", "7")]
    [InlineData(HttpStatusCode.BadRequest, """{"jsonrpc":2,"error":{"code":7,"message":"Guia no anulable"},"id":777}""", "7")]
    [InlineData(HttpStatusCode.OK, """{"jsonrpc":2,"result":{"error":true,"errorMessage":"Guia no anulable"},"error":null,"id":777}""", "error")]
    public async Task ACancellationErrorIsARejectionWithItsMessage(HttpStatusCode status, string answer, string code)
    {
        _api.On(GuidesPath, status, answer);

        var outcome = await _client.CancelGuideAsync(Credentials, "73940115716", TestContext.Current.CancellationToken);

        var rejected = Assert.IsType<CoordinadoraCancelOutcome.Rejected>(outcome);
        Assert.Equal((code, "Guia no anulable"), (rejected.Code, rejected.Message));
        Assert.Single(_api.Requests);
    }

    [Fact]
    public async Task ACancellationRejectionIsLoggedWithoutSecretsNorItsMessage()
    {
        var hash = CoordinadoraApiClient.GuidesPasswordHash(GuidesPassword);
        _api.On(GuidesPath, HttpStatusCode.OK, JsonSerializer.Serialize(new { jsonrpc = 2, error = new { code = 7, message = $"Guia no anulable para {GuidesPassword} y {hash}" }, id = 777 }));

        var outcome = await _client.CancelGuideAsync(Credentials, "73940115716", TestContext.Current.CancellationToken);

        Assert.Equal("Guia no anulable para *** y ***", Assert.IsType<CoordinadoraCancelOutcome.Rejected>(outcome).Message);
        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Guias.anularGuia", entry.Text, StringComparison.Ordinal);
        Assert.Contains(Credentials.ConnectionId.ToString(), entry.Text, StringComparison.Ordinal);
        Assert.Contains("code 7", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Guia no anulable", entry.Text, StringComparison.Ordinal);
        AssertNoSecrets(entry.Text);
    }

    // Todo lo que no es result: true con 2xx es «sin respuesta»: no se sabe si la guía quedó anulada, así que no se libera el pedido.
    [Theory]
    [InlineData("network", 0, "", "network")]
    [InlineData("timeout", 0, "", "timeout")]
    [InlineData("body", 500, """{"jsonrpc":2,"error":{"code":7,"message":"Internal error"},"id":777}""", "http_500")]
    [InlineData("body", 502, "<html>bad gateway</html>", "http_502")]
    [InlineData("body", 500, """{"jsonrpc":2,"error":null,"result":true}""", "http_500")]
    [InlineData("body", 302, "", "http_302")]
    [InlineData("body", 403, "Forbidden by policy", "http_403")]
    [InlineData("body", 404, """{"jsonrpc":2,"error":null,"result":true}""", "http_404")]
    [InlineData("body", 200, "<html>mantenimiento</html>", "invalid_response")]
    [InlineData("body", 200, "[1,2]", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":2,"id":777}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":2,"error":null,"result":null}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":2,"error":null,"result":false}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":2,"error":null,"result":"true"}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":2,"error":null,"result":1}""", "invalid_response")]
    [InlineData("body", 200, """{"jsonrpc":2,"error":null,"result":{}}""", "invalid_response")]
    public async Task ACancellationWithoutAUsableAnswerIsTransientAndIsNotResent(string kind, int status, string body, string reason)
    {
        switch (kind)
        {
            case "network":
                _api.Throw(GuidesPath, new HttpRequestException("refused"));
                break;
            case "timeout":
                _api.Throw(GuidesPath, new TaskCanceledException("timed out", new TimeoutException()));
                break;
            default:
                _api.On(GuidesPath, (HttpStatusCode)status, body);
                break;
        }

        var outcome = await _client.CancelGuideAsync(Credentials, "73940115716", TestContext.Current.CancellationToken);

        Assert.Equal(reason, Assert.IsType<CoordinadoraCancelOutcome.Transient>(outcome).Reason);
        Assert.Single(_api.Requests);
    }

    // Un `error` que no es un objeto (false, "", 0) no es un rechazo: sólo un objeto lo es.
    [Theory]
    [InlineData("false")]
    [InlineData("\"\"")]
    [InlineData("0")]
    public async Task AnErrorThatIsNotAnObjectIsNotARejection(string error)
    {
        _api.On(GuidesPath, HttpStatusCode.OK, "{\"jsonrpc\":\"2.0\",\"result\":{\"codigo_remision\":\"12345678901\",\"pdf_rotulo\":\"\"},\"error\":" + error + ",\"id\":0}");

        var outcome = await _client.CreateGuideAsync(Credentials, new CoordinadoraGuideRequest("{}"), TestContext.Current.CancellationToken);

        Assert.Equal("12345678901", Assert.IsType<CoordinadoraGuideOutcome.Created>(outcome).GuideNumber);
    }

    [Fact]
    public async Task ALabelWithAnErrorThatIsNotAnObjectStillReadsTheRotulos()
    {
        _api.On(GuidesPath, HttpStatusCode.OK, "{\"jsonrpc\":\"2.0\",\"result\":{\"error\":false,\"rotulos\":\"" + PdfBase64 + "\"},\"error\":false,\"id\":777}");

        Assert.Equal(PdfBytes, await _client.PrintLabelAsync(Credentials, "58", "1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ALocalClientIdRejectionIsLoggedWithItsReasonAndNoData()
    {
        await _client.CreateGuideAsync(Credentials with { ClientId = "abc" }, new CoordinadoraGuideRequest("""{"nombre_destinatario":"Nombre Secreto Destinatario"}"""), TestContext.Current.CancellationToken);

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Guias.generarGuia", entry.Text, StringComparison.Ordinal);
        Assert.Contains(Credentials.ConnectionId.ToString(), entry.Text, StringComparison.Ordinal);
        Assert.Contains("client_id_invalid", entry.Text, StringComparison.Ordinal);
        AssertNoSecrets(entry.Text);
        Assert.DoesNotContain("abc", entry.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALabelWithANonNumericClientIdIsLoggedWithItsReasonAndNoData()
    {
        await Assert.ThrowsAsync<ResourceConflictException>(
            () => _client.PrintLabelAsync(Credentials with { ClientId = "abc" }, "58", "1", TestContext.Current.CancellationToken));

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Guias.imprimirRotulos", entry.Text, StringComparison.Ordinal);
        Assert.Contains(Credentials.ConnectionId.ToString(), entry.Text, StringComparison.Ordinal);
        Assert.Contains("client_id_invalid", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("abc", entry.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePasswordHashIsSha256InLowercaseHex()
    {
        Assert.Equal("2bb80d537b1da3e38bd30361aa855686bde0eacd7162fef6a25fe97bf527a25b", CoordinadoraApiClient.GuidesPasswordHash("secret"));
        Assert.Equal(64, CoordinadoraApiClient.GuidesPasswordHash(GuidesPassword).Length);
    }

    [Fact]
    public void TheCredentialsNeverPrintTheirSecrets()
    {
        var text = Credentials.ToString();

        Assert.DoesNotContain(ApiKey, text, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiPassword, text, StringComparison.Ordinal);
        Assert.DoesNotContain(GuidesPassword, text, StringComparison.Ordinal);
        Assert.Contains(Credentials.ConnectionId.ToString(), text, StringComparison.Ordinal);
    }

}

internal sealed class CoordinadoraHttpStub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<CoordinadoraStubRequest> _requests = new();

    public IReadOnlyCollection<CoordinadoraStubRequest> Requests => _requests;

    public void On(string path, HttpStatusCode status, string body) =>
        _routes[path] = () => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };

    public void Throw(string path, Exception exception) => _routes[path] = () => throw exception;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var path = request.RequestUri!.AbsolutePath;
        _requests.Enqueue(new CoordinadoraStubRequest(request.RequestUri.ToString(), request.Content?.Headers.ContentType?.ToString() ?? string.Empty, body));
        return _routes.TryGetValue(path, out var answer) ? answer() : throw new InvalidOperationException($"No stub for {request.Method} {path}.");
    }
}

internal sealed record CoordinadoraStubRequest(string Uri, string ContentType, string? Body);

internal sealed class CapturingLogger : ILogger<CoordinadoraApiClient>
{
    private readonly List<(LogLevel Level, string Text)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Text)> Entries
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries];
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        // El texto formateado y el de la excepción: lo que un sumidero de logs vería.
        lock (_entries)
        {
            _entries.Add((logLevel, formatter(state, exception) + exception));
        }
    }
}
