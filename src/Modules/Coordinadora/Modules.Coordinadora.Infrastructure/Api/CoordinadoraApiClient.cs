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
/// Spec 2026-11-21 §3 y spec 2026-12-17: el cliente de Coordinadora. Los dos servidores hablan JSON-RPC 2.0: el AGS (<c>Cotizador.cotizar</c>, con
/// <c>nit</c>, <c>apikey</c> y <c>clave</c> dentro de <c>p</c>) y el de guías (<c>Guias.generarGuia</c>, <c>Guias.imprimirRotulos</c> y
/// <c>Guias.anularGuia</c>, con <c>usuario</c> y <c>clave</c> = SHA-256 hex de la contraseña dentro de <c>params</c>; el <c>id_cliente</c> como número).
/// Timeout de 30 s.
/// <b>Sin reintentos propios y sin reenvío</b>: no hay clave de idempotencia. Un <c>error</c> de JSON-RPC o un <c>result.error</c> es
/// <c>Rejected</c> (con el mensaje, sin credenciales) si llega con 2xx o 4xx; todo 5xx (con o sin <c>error</c>: el servidor pudo fallar después de
/// crear la guía), 3xx, timeout, red o una respuesta ilegible son <c>Transient</c> en guías. La cotización sí lee un <c>error</c> con 5xx como rechazo.
/// El cliente HTTP no tiene loggers (<c>RemoveAllLoggers</c>) y el log propio de esta clase nunca lleva el cuerpo, las credenciales, un PDF ni el
/// texto libre de Coordinadora: sólo la operación, la conexión, el código o el motivo y la longitud del mensaje.
/// </summary>
internal sealed partial class CoordinadoraApiClient(HttpClient httpClient, IOptions<CoordinadoraOptions> options, ILogger<CoordinadoraApiClient> logger) : ICoordinadoraApi
{
    public const string HttpClientName = "coordinadora";

    public const string QuoteMethod = "Cotizador.cotizar";
    public const string CreateGuideMethod = "Guias.generarGuia";
    public const string PrintLabelsMethod = "Guias.imprimirRotulos";
    public const string CancelGuideMethod = "Guias.anularGuia";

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

        var reply = await SendAsync(options.Value.AgsUri(), body, "application/json", cancellationToken);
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
                return QuoteRefused(credentials, error);
            }

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var result) && result.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                // Un result que el AGS usa para avisar un error (V-4): {"error": "...", ...} o un texto pelado.
                if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("error", out var resultError)
                    && resultError.ValueKind is not (JsonValueKind.Null or JsonValueKind.False or JsonValueKind.Undefined))
                {
                    return QuoteRefused(credentials, resultError);
                }

                return new CoordinadoraQuoteOutcome.Quoted(result.GetRawText(), FreightTotalOf(result));
            }

            return reply.Status is >= 200 and < 300
                ? new CoordinadoraQuoteOutcome.Transient("invalid_response")
                : new CoordinadoraQuoteOutcome.Rejected($"http_{reply.Status}", string.Empty);
        }
    }

    // El rechazo del AGS es texto externo como el de guías y pasa por el mismo lugar: código seguro, mensaje sin credenciales y log sin él.
    private CoordinadoraQuoteOutcome.Rejected QuoteRefused(CoordinadoraCredentials credentials, JsonElement error)
    {
        var refused = Refused(credentials, QuoteMethod, JsonText(error, "code"), JsonText(error, "message") ?? "error");
        return new CoordinadoraQuoteOutcome.Rejected(refused.Code, refused.Message);
    }

    /// <summary>Un número que Coordinadora devuelve como texto (<c>"12345.00"</c>), con cultura invariante.</summary>
    private static decimal? Number(string? text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;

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

                if (value.ValueKind == JsonValueKind.String && Number(value.GetString()) is { } parsed)
                {
                    return parsed;
                }
            }
        }

        return null;
    }

    // --- Guías (JSON-RPC 2.0) ---

    /// <summary>
    /// Lo que el servidor de guías contestó, ya clasificado (spec 2026-12-17 deuda, D-6): un solo lugar decide qué es una respuesta
    /// utilizable, qué es un rechazo y qué es «sin respuesta», y un solo lugar limpia el texto externo y escribe el log.
    /// </summary>
    private abstract record GuideReply
    {
        /// <summary>Sin respuesta utilizable: no se sabe qué quedó en Coordinadora.</summary>
        internal sealed record NoAnswer(string Reason) : GuideReply;

        /// <summary>Un rechazo de Coordinadora: <c>Code</c> ya es un identificador corto y <c>Message</c> viene limpio.</summary>
        internal sealed record Refused(string Code, string Message) : GuideReply;

        /// <summary>El <c>result</c> utilizable, copiado para sobrevivir al <see cref="JsonDocument"/> de la respuesta.</summary>
        internal sealed record Answered(JsonElement Result) : GuideReply;
    }

    /// <summary>
    /// Clasifica la respuesta de <c>generarGuia</c>, <c>imprimirRotulos</c> o <c>anularGuia</c>. Un status 5xx es «sin respuesta» <b>siempre</b>,
    /// traiga o no un <c>error</c>: el servidor pudo fallar después de actuar, y reenviar la guía (o liberar el pedido) la cobraría dos veces. Un
    /// <c>error</c> objeto con 2xx o 4xx, o un <c>result.error: true</c>, es un rechazo. <paramref name="isUsable"/> dice qué <c>result</c> sirve a
    /// esa operación; lo que no sirve es «sin respuesta». El log lleva la operación, la conexión, el código seguro o el motivo y la longitud del
    /// mensaje ya limpio: nunca el cuerpo, las credenciales, un PDF ni el texto libre de Coordinadora.
    /// </summary>
    private GuideReply ClassifyGuidesReply(
        CoordinadoraCredentials credentials, string operation, Reply reply, Func<JsonElement, bool> isUsable)
    {
        if (reply.TransientReason is { } transient)
        {
            return LogNoAnswer(credentials, operation, transient);
        }

        if (reply.Status >= 500)
        {
            return LogNoAnswer(credentials, operation, $"http_{reply.Status}");
        }

        // Sin cuerpo JSON no se sabe qué quedó en Coordinadora: sin respuesta, y lo resuelve una persona. Nada se reenvía.
        var invalid = reply.Status is >= 200 and < 300 ? "invalid_response" : $"http_{reply.Status}";
        if (!TryParse(reply.Body, out var document))
        {
            return LogNoAnswer(credentials, operation, invalid);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return LogNoAnswer(credentials, operation, invalid);
            }

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                // Sólo un objeto es un error de JSON-RPC (false, "" o 0 no lo son). Sin message no se vuelca el objeto: su data podría ecoar los params, clave incluida.
                return Refused(credentials, operation, JsonText(error, "code"), JsonText(error, "message"));
            }

            if (!root.TryGetProperty("result", out var result))
            {
                return LogNoAnswer(credentials, operation, invalid);
            }

            if (result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("error", out var resultError) && resultError.ValueKind == JsonValueKind.True)
            {
                return Refused(credentials, operation, null, JsonText(result, "errorMessage"));
            }

            return isUsable(result) ? new GuideReply.Answered(result.Clone()) : LogNoAnswer(credentials, operation, invalid);
        }
    }

    /// <summary>Crear y rótulo sólo sirven con un <c>result</c> objeto.</summary>
    private static bool IsResultObject(JsonElement result) => result.ValueKind == JsonValueKind.Object;

    private GuideReply.NoAnswer LogNoAnswer(CoordinadoraCredentials credentials, string operation, string reason)
    {
        LogCallFailed(logger, operation, credentials.ConnectionId, reason);
        return new GuideReply.NoAnswer(reason);
    }

    private GuideReply.Refused Refused(CoordinadoraCredentials credentials, string operation, string? code, string? message)
    {
        // El código es texto externo: el mismo valor seguro va al log, a error_code, al DTO, a la auditoría y al detalle del 422 del rótulo.
        var safeCode = SafeCode(code ?? "error");
        var clean = CleanMessage(message, credentials);
        var length = clean.Length;
        LogCallRejected(logger, operation, credentials.ConnectionId, safeCode, length);
        return new GuideReply.Refused(safeCode, clean);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Coordinadora {Operation} for connection {ConnectionId} was not sent ({Reason}).")]
    private static partial void LogCallNotSent(ILogger logger, string operation, Guid connectionId, string reason);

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
            LogCallNotSent(logger, CreateGuideMethod, credentials.ConnectionId, "client_id_invalid");
            return new CoordinadoraGuideOutcome.Rejected("client_id_invalid", ClientIdInvalidMessage);
        }

        p["id_cliente"] = clientId;

        var reply = await SendGuidesAsync(credentials, CreateGuideMethod, 0, p, cancellationToken);
        return ClassifyGuidesReply(credentials, CreateGuideMethod, reply, IsResultObject) switch
        {
            GuideReply.NoAnswer noAnswer => new CoordinadoraGuideOutcome.Transient(noAnswer.Reason),
            GuideReply.Refused refused => new CoordinadoraGuideOutcome.Rejected(refused.Code, refused.Message),
            GuideReply.Answered answered => CreatedFrom(credentials, answered.Result),
            _ => throw new InvalidOperationException("Unknown guides reply."),
        };
    }

    private CoordinadoraGuideOutcome CreatedFrom(CoordinadoraCredentials credentials, JsonElement result)
    {
        // Created sólo con un número de guía de verdad (la regla del /resolve manual): un result sin él, o con uno que no se puede usar como
        // nombre de archivo, no dice qué quedó en Coordinadora. No se recorta ni se limpia: la guía pudo crearse y una persona la resuelve.
        var guideNumber = JsonText(result, "codigo_remision")?.Trim();
        if (!CoordinadoraShipment.IsValidGuideNumber(guideNumber))
        {
            return new CoordinadoraGuideOutcome.Transient(LogNoAnswer(credentials, CreateGuideMethod, "invalid_response").Reason);
        }

        // pdf_guia no se guarda (decisión pendiente (c) del spec 2026-12-17): el dominio tiene un solo PDF, el rótulo.
        return new CoordinadoraGuideOutcome.Created(guideNumber, DecodePdf(JsonText(result, "pdf_rotulo")));
    }

    public async Task<byte[]> PrintLabelAsync(
        CoordinadoraCredentials credentials, string labelId, string guideNumber, CancellationToken cancellationToken)
    {
        var clientId = ClientIdOrConflict(credentials, PrintLabelsMethod);
        var parameters = new JsonObject
        {
            ["id_rotulo"] = labelId,
            // El tipo JSON del elemento no está en el contrato probado: texto, como el número de guía del dominio (se confirma en la tarjeta 179).
            ["codigos_remisiones"] = new JsonArray(guideNumber.Trim()),
        };
        var reply = await SendGuidesAsync(credentials, PrintLabelsMethod, clientId, parameters, cancellationToken);
        switch (ClassifyGuidesReply(credentials, PrintLabelsMethod, reply, IsResultObject))
        {
            case GuideReply.NoAnswer noAnswer:
                throw new ServiceUnavailableException(CoordinadoraErrorCodes.Unavailable, $"Coordinadora did not answer ({noAnswer.Reason}).");
            case GuideReply.Refused refused:
                // Sólo el código: el mensaje de la excepción llega al log, y el texto de Coordinadora puede repetir datos del destinatario.
                throw new CoordinadoraDomainException(CoordinadoraErrorCodes.CarrierRejected, $"Coordinadora rejected the label ({refused.Code}).");
            case GuideReply.Answered answered when DecodePdf(JsonText(answered.Result, "rotulos")) is { } pdf:
                return pdf;
        }

        LogNoAnswer(credentials, PrintLabelsMethod, "no_label");
        throw new ServiceUnavailableException(CoordinadoraErrorCodes.Unavailable, "Coordinadora answered the label without a PDF.");
    }

    // Rastreo: Coordinadora no tiene contrato JSON-RPC verificado (V-5). No se inventa y no se llama: la fila no cambia.
    public Task<CoordinadoraTracking> TrackAsync(CoordinadoraCredentials credentials, string guideNumber, CancellationToken cancellationToken) =>
        throw new ServiceUnavailableException(
            CoordinadoraErrorCodes.Unavailable,
            "Coordinadora tracking (Guias.rastreoSimple) has no verified JSON-RPC contract yet (V-5).");

    public async Task<CoordinadoraCancelOutcome> CancelGuideAsync(
        CoordinadoraCredentials credentials, string guideNumber, CancellationToken cancellationToken)
    {
        var clientId = ClientIdOrConflict(credentials, CancelGuideMethod);
        var parameters = new JsonObject { ["codigo_remision"] = guideNumber.Trim() };
        var reply = await SendGuidesAsync(credentials, CancelGuideMethod, clientId, parameters, cancellationToken);

        // La única respuesta verificada es result: true con 2xx; tomar otra por éxito liberaría el pedido de una guía que sigue viva.
        var succeeded = reply.Status is >= 200 and < 300;
        return ClassifyGuidesReply(credentials, CancelGuideMethod, reply, result => succeeded && result.ValueKind == JsonValueKind.True) switch
        {
            GuideReply.NoAnswer noAnswer => new CoordinadoraCancelOutcome.Transient(noAnswer.Reason),
            GuideReply.Refused refused => new CoordinadoraCancelOutcome.Rejected(refused.Code, refused.Message),
            GuideReply.Answered => new CoordinadoraCancelOutcome.Cancelled(),
            _ => throw new InvalidOperationException("Unknown guides reply."),
        };
    }

    private const string ClientIdInvalidMessage = "The Coordinadora client id of the connection must be a number (id_cliente).";

    /// <summary>El <c>id_cliente</c> viaja como número; el campo de la conexión es texto (<c>^[0-9A-Za-z_-]{1,32}$</c>).</summary>
    private static bool TryClientId(CoordinadoraCredentials credentials, out long clientId) =>
        long.TryParse(credentials.ClientId, NumberStyles.None, CultureInfo.InvariantCulture, out clientId);

    /// <summary>Rótulo y anulación: sin <c>id_cliente</c> numérico no se llama y es 409. Coordinadora no rechazó nada: es la conexión la que no sirve.
    /// Crear no pasa por aquí: devuelve un rechazo, que libera el pedido.</summary>
    private long ClientIdOrConflict(CoordinadoraCredentials credentials, string operation)
    {
        if (TryClientId(credentials, out var clientId))
        {
            return clientId;
        }

        LogCallNotSent(logger, operation, credentials.ConnectionId, "client_id_invalid");
        throw new ResourceConflictException(CoordinadoraErrorCodes.ConnectionUnavailable, ClientIdInvalidMessage);
    }

    /// <summary>Una llamada al servidor de guías: agrega <c>usuario</c> y <c>clave</c> a los <c>params</c> y la manda por JSON-RPC.</summary>
    private Task<Reply> SendGuidesAsync(
        CoordinadoraCredentials credentials, string method, long id, JsonObject parameters, CancellationToken cancellationToken)
    {
        parameters["usuario"] = credentials.GuidesUser;
        parameters["clave"] = GuidesPasswordHash(credentials.GuidesPassword);
        return SendAsync(options.Value.GuidesUri(), JsonRpcBody(method, id, parameters), "application/json", cancellationToken);
    }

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

    private async Task<Reply> SendAsync(Uri uri, string body, string mediaType, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType),
            };
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
            var status = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            // Un 5xx con un error JSON-RPC conserva su cuerpo para la cotización, que lo lee como rechazo. En guías todo 5xx es «sin respuesta»
            // (ClassifyGuidesReply mira el status antes que el cuerpo).
            var transient = status >= 500 && !LooksLikeJsonRpcError(text)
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

        // El hash va primero (el servidor podría repetirlo en mayúsculas); la contraseña, el apikey y la clave del AGS son secretos: se
        // reemplazan como subcadena, y un `***` de más es preferible a uno de menos. El usuario no es secreto y puede ser corto («ana»):
        // sólo como palabra entera, para no dejar ilegible «Mañana».
        message = message.Replace(GuidesPasswordHash(credentials.GuidesPassword), "***", StringComparison.OrdinalIgnoreCase);
        foreach (var secret in new[] { credentials.GuidesPassword, credentials.ApiKey, credentials.ApiPassword })
        {
            if (!string.IsNullOrEmpty(secret))
            {
                message = message.Replace(secret, "***", StringComparison.Ordinal);
            }
        }

        message = MaskWholeWord(message, credentials.GuidesUser);

        // Sin caracteres de control: el texto viene de fuera y llega a la base, a la pantalla y a la respuesta.
        message = new string([.. message.Select(character => char.IsControl(character) ? ' ' : character)]);
        return CoordinadoraText.Cap(message.Trim(), CoordinadoraShipment.ErrorDetailMaxLength) ?? string.Empty;
    }

    /// <summary>
    /// Reemplaza <paramref name="word"/> por <c>***</c>, sin distinguir mayúsculas, sólo donde es una palabra entera: ni el carácter anterior ni el
    /// siguiente es letra, dígito, <c>_</c> ni <c>-</c> (o es el borde del texto). El punto y la arroba son borde: «ana.» y «ana@empresa.com» enmascaran <c>ana</c>.
    /// </summary>
    private static string MaskWholeWord(string message, string word)
    {
        if (string.IsNullOrEmpty(word))
        {
            return message;
        }

        var masked = new StringBuilder(message.Length);
        var from = 0;
        while (true)
        {
            var at = message.IndexOf(word, from, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                break;
            }

            var end = at + word.Length;
            var whole = (at == 0 || !IsWordCharacter(message[at - 1])) && (end == message.Length || !IsWordCharacter(message[end]));
            masked.Append(message, from, at - from).Append(whole ? "***" : message.Substring(at, word.Length));
            from = end;
        }

        return masked.Append(message, from, message.Length - from).ToString();
    }

    private static bool IsWordCharacter(char character) => char.IsLetterOrDigit(character) || character is '_' or '-';

    // Un PDF empieza por "%PDF".
    private static readonly byte[] PdfMagic = "%PDF"u8.ToArray();

    /// <summary>Un PDF en base64 ya decodificado; vacío, ilegible o que no empieza por <c>%PDF</c> es <c>null</c> (no degrada una guía creada: el rótulo se pide en vivo).</summary>
    private static byte[]? DecodePdf(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(base64.Trim());
            return bytes.AsSpan().StartsWith(PdfMagic) ? bytes : null;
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
