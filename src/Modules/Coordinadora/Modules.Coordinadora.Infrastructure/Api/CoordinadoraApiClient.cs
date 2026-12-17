using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Coordinadora.Application;
using Modules.Coordinadora.Domain;

namespace Modules.Coordinadora.Infrastructure.Api;

/// <summary>
/// Spec 2026-11-21 §3: el cliente de Coordinadora. Dos servidores, dos protocolos: el AGS por JSON-RPC 2.0 (<c>Cotizador.cotizar</c>, con
/// <c>nit</c>, <c>apikey</c> y <c>clave</c> dentro de <c>p</c>) y el de guías por SOAP 1.2 (<c>Guias_*</c>, con <c>id_cliente</c>, <c>usuario</c> y
/// <c>clave</c> = SHA-256 hex de la contraseña dentro de <c>p</c>). Timeout de 30 s. <b>Sin reintentos propios y sin reenvío</b>: no hay clave
/// de idempotencia. 5xx, timeout, red o una respuesta ilegible son <c>Transient</c>; un <c>Fault</c> o un <c>error</c> de JSON-RPC, <c>Rejected</c>.
/// El cliente no tiene loggers (<c>RemoveAllLoggers</c>): ni las claves ni el destinatario salen a un log, y ningún mensaje de esta clase
/// interpola el cuerpo.
/// </summary>
internal sealed partial class CoordinadoraApiClient(HttpClient httpClient, IOptions<CoordinadoraOptions> options, ILogger<CoordinadoraApiClient> logger) : ICoordinadoraApi
{
    public const string HttpClientName = "coordinadora";

    public const string QuoteMethod = "Cotizador.cotizar";
    public const string CreateGuideMethod = "Guias.generarGuia";
    public const string PrintLabelsMethod = "Guias.imprimirRotulos";
    public const string TrackOperation = "Guias_rastreoSimple";
    public const string CancelOperation = "Guias_anularGuia";

    /// <summary>Fragmentos de nombre de elemento que delatan un dato del destinatario: no entran en el rastreo aplanado (V-5).</summary>
    internal static readonly string[] RecipientFieldFragments = ["destinatario", "direccion", "telefono", "nombre", "nit", "documento", "correo", "email", "remitente"];

    /// <summary>Sin redirecciones: las claves no viajan a otro host.</summary>
    internal static SocketsHttpHandler CreatePrimaryHandler() => new() { AllowAutoRedirect = false };

    /// <summary>30 s por llamada y <c>User-Agent: qep-coordinadora</c>.</summary>
    internal static void ConfigureClient(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("qep-coordinadora");
    }

    /// <summary>La <c>clave</c> del servidor de guías: SHA-256 de la contraseña, en hexadecimal minúsculo (cliente PHP de referencia).</summary>
    internal static string GuidesPasswordHash(string password) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(password)));

    // --- AGS (JSON-RPC) ---

    public async Task<CoordinadoraQuoteOutcome> QuoteAsync(
        CoordinadoraCredentials credentials, CoordinadoraQuoteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var p = JsonNode.Parse(request.Json)?.AsObject() ?? throw new ArgumentException("The quote request must be a JSON object.", nameof(request));
        p["nit"] = credentials.Nit;
        p["apikey"] = credentials.ApiKey;
        p["clave"] = credentials.ApiPassword;
        var body = JsonRpcBody(QuoteMethod, 1, new JsonObject { ["p"] = p });

        var reply = await SendAsync(options.Value.AgsUri(), body, "application/json", null, cancellationToken);
        if (reply.TransientReason is { } transient)
        {
            return new CoordinadoraQuoteOutcome.Transient(transient);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(reply.Body);
        }
        catch (JsonException)
        {
            return reply.Status is >= 200 and < 300
                ? new CoordinadoraQuoteOutcome.Transient("invalid_response")
                : new CoordinadoraQuoteOutcome.Rejected($"http_{reply.Status}", string.Empty);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error) && error.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                // Sin message no se vuelca el objeto: podría ecoar los parámetros recibidos, apikey y clave incluidas.
                return new CoordinadoraQuoteOutcome.Rejected(JsonText(error, "code") ?? "error", JsonText(error, "message") ?? "error");
            }

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var result) && result.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                // Un result que el AGS usa para avisar un error (V-4): {"error": "...", ...} o un texto pelado.
                if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("error", out var resultError)
                    && resultError.ValueKind is not (JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined))
                {
                    return new CoordinadoraQuoteOutcome.Rejected(JsonText(resultError, "code") ?? "error", JsonText(resultError, "message") ?? "error");
                }

                return new CoordinadoraQuoteOutcome.Quoted(result.GetRawText(), FreightTotalOf(result));
            }

            return reply.Status is >= 200 and < 300
                ? new CoordinadoraQuoteOutcome.Transient("invalid_response")
                : new CoordinadoraQuoteOutcome.Rejected($"http_{reply.Status}", string.Empty);
        }
    }

    /// <summary>El flete total del <c>result</c>: <c>flete_total</c> o <c>total</c>, en el objeto o en el primer elemento de un arreglo (V-4).</summary>
    internal static decimal? FreightTotalOf(JsonElement result)
    {
        var scope = result.ValueKind == JsonValueKind.Array ? result.EnumerateArray().FirstOrDefault() : result;
        if (scope.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in new[] { "flete_total", "total", "valor_flete", "flete" })
        {
            if (scope.TryGetProperty(name, out var value))
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
                {
                    return number;
                }

                if (value.ValueKind == JsonValueKind.String && CoordinadoraSoap.Number(value.GetString()) is { } parsed)
                {
                    return parsed;
                }
            }
        }

        return null;
    }

    // --- Guías (SOAP 1.2) ---

    // El log lleva la operación, la conexión, el código o el motivo y, en un rechazo, el mensaje ya limpio y recortado. Nunca el cuerpo de la
    // petición ni el de la respuesta, ni credenciales, ni un PDF.
    private CoordinadoraGuideOutcome.Rejected GuideRejected(CoordinadoraCredentials credentials, string code, string message)
    {
        LogCallRejected(logger, CreateGuideMethod, credentials.ConnectionId, SafeCode(code), message.Length);
        return new CoordinadoraGuideOutcome.Rejected(code, message);
    }

    private CoordinadoraGuideOutcome.Transient GuideFailed(CoordinadoraCredentials credentials, string reason)
    {
        LogCallFailed(logger, CreateGuideMethod, credentials.ConnectionId, reason);
        return new CoordinadoraGuideOutcome.Transient(reason);
    }

    // El mensaje libre de Coordinadora puede repetir el nombre, el teléfono y la dirección del destinatario: el log sólo lleva su longitud.
    // El mensaje completo (sin credenciales) va a error_detail.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Coordinadora rejected {Operation} for connection {ConnectionId} (code {Code}, message length {MessageLength}).")]
    private static partial void LogCallRejected(ILogger logger, string operation, Guid connectionId, string code, int messageLength);

    /// <summary>El <c>code</c> es texto externo: sólo entra al log si es un identificador corto; si no, el literal <c>error</c>.</summary>
    private static string SafeCode(string code) =>
        code.Length is >= 1 and <= 32 && code.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-') ? code : "error";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Coordinadora {Operation} for connection {ConnectionId} got no usable answer ({Reason}); the guide is not resent.")]
    private static partial void LogCallFailed(ILogger logger, string operation, Guid connectionId, string reason);

    public async Task<CoordinadoraGuideOutcome> CreateGuideAsync(
        CoordinadoraCredentials credentials, CoordinadoraGuideRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var p = JsonNode.Parse(request.Json)?.AsObject() ?? throw new ArgumentException("The guide request must be a JSON object.", nameof(request));
        if (!TryClientId(credentials, out var clientId))
        {
            // Nada salió a Coordinadora: liberar el pedido es seguro.
            return new CoordinadoraGuideOutcome.Rejected("client_id_invalid", ClientIdInvalidMessage);
        }

        p["id_cliente"] = clientId;
        p["usuario"] = credentials.GuidesUser;
        p["clave"] = GuidesPasswordHash(credentials.GuidesPassword);
        var body = JsonRpcBody(CreateGuideMethod, 0, p);

        var reply = await SendAsync(options.Value.GuidesUri(), body, "application/json", null, cancellationToken);
        if (reply.TransientReason is { } transient)
        {
            return GuideFailed(credentials, transient);
        }

        // Sin cuerpo JSON no se sabe qué quedó en Coordinadora: Unknown, y lo resuelve una persona. Nada se reenvía.
        var invalid = reply.Status is >= 200 and < 300 ? "invalid_response" : $"http_{reply.Status}";
        if (!TryParse(reply.Body, out var document))
        {
            return GuideFailed(credentials, invalid);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return GuideFailed(credentials, invalid);
            }

            if (root.TryGetProperty("error", out var error) && error.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                // Sin message no se vuelca el objeto: su data podría ecoar los params, clave incluida.
                return GuideRejected(credentials, JsonText(error, "code") ?? "error", CleanMessage(JsonText(error, "message"), credentials));
            }

            if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            {
                return GuideFailed(credentials, invalid);
            }

            if (result.TryGetProperty("error", out var resultError) && resultError.ValueKind == JsonValueKind.True)
            {
                return GuideRejected(credentials, "error", CleanMessage(JsonText(result, "errorMessage"), credentials));
            }

            // Created sólo con un número de guía de verdad: un result sin él no dice qué quedó en Coordinadora.
            var guideNumber = JsonText(result, "codigo_remision")?.Trim();
            if (string.IsNullOrEmpty(guideNumber))
            {
                return GuideFailed(credentials, "invalid_response");
            }

            // pdf_guia no se guarda (decisión pendiente (c) del spec 2026-12-17): el dominio tiene un solo PDF, el rótulo.
            return new CoordinadoraGuideOutcome.Created(guideNumber, DecodePdf(JsonText(result, "pdf_rotulo")));
        }
    }

    public async Task<byte[]> PrintLabelAsync(
        CoordinadoraCredentials credentials, string labelId, string guideNumber, CancellationToken cancellationToken)
    {
        if (!TryClientId(credentials, out var clientId))
        {
            throw new ResourceConflictException(CoordinadoraErrorCodes.ConnectionUnavailable, ClientIdInvalidMessage);
        }

        var parameters = new JsonObject
        {
            ["id_rotulo"] = labelId,
            // El tipo JSON del elemento no está en el contrato probado: texto, como el número de guía del dominio (se confirma en la tarjeta 179).
            ["codigos_remisiones"] = new JsonArray(guideNumber.Trim()),
            ["usuario"] = credentials.GuidesUser,
            ["clave"] = GuidesPasswordHash(credentials.GuidesPassword),
        };
        var reply = await SendAsync(options.Value.GuidesUri(), JsonRpcBody(PrintLabelsMethod, clientId, parameters), "application/json", null, cancellationToken);
        if (reply.TransientReason is { } transient)
        {
            LogCallFailed(logger, PrintLabelsMethod, credentials.ConnectionId, transient);
            throw new ServiceUnavailableException(CoordinadoraErrorCodes.Unavailable, $"Coordinadora did not answer ({transient}).");
        }

        if (!TryParse(reply.Body, out var document))
        {
            LogCallFailed(logger, PrintLabelsMethod, credentials.ConnectionId, "invalid_response");
            throw new ServiceUnavailableException(CoordinadoraErrorCodes.Unavailable, $"Coordinadora answered the label unreadably (HTTP {reply.Status}).");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error) && error.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                throw LabelRejected(credentials, JsonText(error, "code") ?? "error", JsonText(error, "message"));
            }

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object)
            {
                if (result.TryGetProperty("error", out var resultError) && resultError.ValueKind == JsonValueKind.True)
                {
                    throw LabelRejected(credentials, "error", JsonText(result, "errorMessage"));
                }

                if (DecodePdf(JsonText(result, "rotulos")) is { } pdf)
                {
                    return pdf;
                }
            }
        }

        LogCallFailed(logger, PrintLabelsMethod, credentials.ConnectionId, "no_label");
        throw new ServiceUnavailableException(CoordinadoraErrorCodes.Unavailable, "Coordinadora answered the label without a PDF.");
    }

    private CoordinadoraDomainException LabelRejected(CoordinadoraCredentials credentials, string code, string? message)
    {
        var clean = CleanMessage(message, credentials);
        LogCallRejected(logger, PrintLabelsMethod, credentials.ConnectionId, SafeCode(code), clean.Length);
        return new CoordinadoraDomainException(CoordinadoraErrorCodes.CarrierRejected, $"Coordinadora rejected the label ({code}): {clean}");
    }

    public async Task<CoordinadoraTracking> TrackAsync(CoordinadoraCredentials credentials, string guideNumber, CancellationToken cancellationToken)
    {
        var parsed = await ReadAsync(credentials, TrackOperation, GuideParameters(guideNumber), cancellationToken);
        // V-5: los nombres probables primero; si no vienen, el cuerpo aplanado para que la pantalla muestre algo y el campo se descubra.
        var status = parsed.Text("estado", "estado_guia", "estado_actual", "descripcion_estado");
        var detail = parsed.Text("descripcion", "detalle", "novedad", "observacion", "observaciones");
        // El cuerpo aplanado deja fuera lo que nombre al destinatario (nombre, dirección, teléfono, documento): tracking_detail sale en el GET.
        return status is null && detail is null
            ? new CoordinadoraTracking(null, CoordinadoraText.Cap(parsed.BodyText(RecipientFieldFragments), CoordinadoraShipment.TrackingDetailMaxLength))
            : new CoordinadoraTracking(status, detail);
    }

    public async Task<CoordinadoraCancelOutcome> CancelGuideAsync(
        CoordinadoraCredentials credentials, string guideNumber, CancellationToken cancellationToken)
    {
        var reply = await SoapAsync(credentials, CancelOperation, GuideParameters(guideNumber), cancellationToken);
        if (reply.TransientReason is { } transient)
        {
            return new CoordinadoraCancelOutcome.Transient(transient);
        }

        var parsed = CoordinadoraSoap.Parse(reply.Body);
        if (parsed is null)
        {
            return reply.Status is >= 200 and < 300
                ? new CoordinadoraCancelOutcome.Transient("invalid_response")
                : new CoordinadoraCancelOutcome.Rejected($"http_{reply.Status}", string.Empty);
        }

        if (parsed.Fault is { } fault)
        {
            return new CoordinadoraCancelOutcome.Rejected(fault.Code, fault.Message);
        }

        var error = parsed.Text("error");
        return error is not null ? new CoordinadoraCancelOutcome.Rejected("rejected", error) : new CoordinadoraCancelOutcome.Cancelled();
    }

    // Las lecturas lanzan: 503 sin respuesta o con una ilegible, 422 carrier_rejected con un Fault.
    private async Task<CoordinadoraSoap.Reply> ReadAsync(
        CoordinadoraCredentials credentials, string operation, string parametersJson, CancellationToken cancellationToken)
    {
        var reply = await SoapAsync(credentials, operation, parametersJson, cancellationToken);
        if (reply.TransientReason is { } transient)
        {
            throw new ServiceUnavailableException(CoordinadoraErrorCodes.Unavailable, $"Coordinadora did not answer ({transient}).");
        }

        var parsed = CoordinadoraSoap.Parse(reply.Body)
            ?? throw new ServiceUnavailableException(CoordinadoraErrorCodes.Unavailable, $"Coordinadora answered without XML (HTTP {reply.Status}).");
        if (parsed.Fault is { } fault)
        {
            throw new CoordinadoraDomainException(
                CoordinadoraErrorCodes.CarrierRejected, $"Coordinadora rejected {operation} ({fault.Code}): {fault.Message}");
        }

        return parsed;
    }

    private static string GuideParameters(string guideNumber) =>
        new JsonObject { ["codigo_remision"] = guideNumber.Trim() }.ToJsonString();

    private Task<Reply> SoapAsync(CoordinadoraCredentials credentials, string operation, string parametersJson, CancellationToken cancellationToken)
    {
        var ns = options.Value.EffectiveGuidesNamespace();
        var envelope = CoordinadoraSoap.Build(
            ns,
            operation,
            parametersJson,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["id_cliente"] = credentials.ClientId,
                ["usuario"] = credentials.GuidesUser,
                ["clave"] = GuidesPasswordHash(credentials.GuidesPassword),
            });
        return SendAsync(options.Value.GuidesUri(), envelope, CoordinadoraSoap.ContentType, $"{ns}#{operation}", cancellationToken);
    }

    private const string ClientIdInvalidMessage = "The Coordinadora client id of the connection must be a number (id_cliente).";

    /// <summary>El <c>id_cliente</c> viaja como número; el campo de la conexión es texto (<c>^[0-9A-Za-z_-]{1,32}$</c>).</summary>
    private static bool TryClientId(CoordinadoraCredentials credentials, out long clientId) =>
        long.TryParse(credentials.ClientId, NumberStyles.None, CultureInfo.InvariantCulture, out clientId);

    // --- Transporte ---

    private static string JsonRpcBody(string method, long id, JsonObject parameters) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = parameters,
            ["id"] = id,
        }.ToJsonString();

    private sealed record Reply(int Status, string Body, string? TransientReason);

    private async Task<Reply> SendAsync(Uri uri, string body, string mediaType, string? soapAction, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType),
            };
            if (soapAction is not null)
            {
                // SOAP 1.2 lleva la acción como parámetro del Content-Type.
                request.Content.Headers.ContentType!.Parameters.Add(new System.Net.Http.Headers.NameValueHeaderValue("action", $"\"{soapAction}\""));
            }

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
            var status = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            // Un 5xx con Fault es un rechazo con cuerpo (el servidor PHP contesta los Fault con 500): el llamador lo lee antes de decidir.
            var transient = status >= 500 && CoordinadoraSoap.Parse(text)?.Fault is null && !LooksLikeJsonRpcError(text)
                ? $"http_{status}"
                : status is >= 300 and < 400 ? $"http_{status}" : null;
            return new Reply(status, text, transient);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Reply(0, string.Empty, "timeout");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return new Reply(0, string.Empty, "network");
        }
    }

    private static bool LooksLikeJsonRpcError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParse(string body, out JsonDocument document)
    {
        try
        {
            document = JsonDocument.Parse(body);
            return true;
        }
        catch (JsonException)
        {
            document = null!;
            return false;
        }
    }

    /// <summary>El mensaje de Coordinadora sin ninguna credencial (<c>***</c>) y recortado a lo que cabe en <c>error_detail</c>; sin mensaje, vacío.</summary>
    private static string CleanMessage(string? message, CoordinadoraCredentials credentials)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        // El hash va primero: la contraseña y el usuario podrían ser parte de otro texto.
        foreach (var secret in new[] { GuidesPasswordHash(credentials.GuidesPassword), credentials.GuidesPassword, credentials.GuidesUser, credentials.ApiKey, credentials.ApiPassword })
        {
            if (!string.IsNullOrEmpty(secret))
            {
                message = message.Replace(secret, "***", StringComparison.Ordinal);
            }
        }

        // Sin caracteres de control: el texto viene de fuera y llega a la base, a la pantalla y a la respuesta.
        message = new string([.. message.Select(character => char.IsControl(character) ? ' ' : character)]);
        return CoordinadoraText.Cap(message.Trim(), CoordinadoraShipment.ErrorDetailMaxLength) ?? string.Empty;
    }

    /// <summary>Un PDF en base64 ya decodificado; vacío o ilegible es <c>null</c> (no degrada una guía creada: el rótulo se pide en vivo).</summary>
    private static byte[]? DecodePdf(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(base64.Trim());
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? JsonText(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True or JsonValueKind.False => value.GetBoolean().ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
    }
}
