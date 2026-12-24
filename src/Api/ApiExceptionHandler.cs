using Bootstrapper.ApiKeys;
using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modules.Platform.Application;

namespace Api;

internal sealed class ApiExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    // El Message de ValidationException es el volcado de FluentValidation ("Validation failed: ... Severity: Error"):
    // sirve en el log, que lo sigue guardando, no en la respuesta. Lo que hay que corregir viaja en `errors`.
    private const string ValidationDetail = "Algunos datos no son válidos. Revisa cada campo e intenta de nuevo.";

    // El Message de una excepción ajena (Npgsql, S3/R2, red, el compilador de otro servicio) lleva tablas, restricciones, hosts internos
    // o cuerpos de error: sirve en el log y en `platform.request_failures`, que lo guardan entero, no en la respuesta. Sólo el 500
    // (el brazo `_` de MapException, la excepción que no es nuestra) lo usa: el 502 y el 503 son excepciones nuestras con un mensaje
    // escrito por nosotros, a veces para la persona, y se conservan. El frontend no decide por este texto sino por `code`.
    private const string UnexpectedDetail = "Ocurrió un error inesperado en el servidor. Intenta de nuevo en unos minutos.";

    // El Message de BadHttpRequestException lo escribe el framework, en inglés y con el tipo CLR del parámetro: tampoco sale.
    private const string UnreadableRequestDetail = "La solicitud no se pudo leer. Revisa los datos e intenta de nuevo.";

    private static readonly Action<ILogger, Exception?> LogUnhandledException =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(5000, nameof(LogUnhandledException)),
            "Unhandled API exception");

    private static readonly Action<ILogger, Exception?> LogRecordingFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(5001, nameof(LogRecordingFailed)),
            "No se pudo registrar la falla en el log de la aplicacion");

    private static readonly Action<ILogger, string, Exception?> LogRequestFailure =
        LoggerMessage.Define<string>(
            LogLevel.Warning,
            new EventId(4000, nameof(LogRequestFailure)),
            "API request failed with code {ErrorCode}");

    // Un 404 casi siempre es una respuesta esperada, no una falla: «el pedido no tiene factura en Siigo» lo pide la pantalla del
    // pedido cada vez que abre uno sin facturar. Como Warning con stack trace llenaba el log de producción. Sin la excepción a
    // propósito: el código basta para buscarlo, y la respuesta lleva el traceId.
    private static readonly Action<ILogger, string, Exception?> LogNotFound =
        LoggerMessage.Define<string>(
            LogLevel.Debug,
            new EventId(4004, nameof(LogNotFound)),
            "API request returned not found with code {ErrorCode}");

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var (status, title, code) = MapException(exception);
        ExternalCallNote.Find(httpContext)?.NoteError(code);

        // El 503 de Integrations (sin llave de cifrado fuera de producción) es una condición de
        // configuración que el mensaje ya explica, no una excepción sin manejar: va como las 4xx.
        // El 502 tampoco: es la respuesta de un servicio externo (Meta), ya registrada con su código.
        if (status >= StatusCodes.Status500InternalServerError
            && status != StatusCodes.Status503ServiceUnavailable
            && status != StatusCodes.Status502BadGateway)
        {
            LogUnhandledException(logger, exception);
        }
        else if (exception is ResourceNotFoundException)
        {
            LogNotFound(logger, code, null);
        }
        else
        {
            LogRequestFailure(logger, code, exception);
        }

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = DetailFor(exception, status),
            Instance = httpContext.Request.Path
        };
        problem.Extensions["code"] = code;
        // La misma cuenta que guarda el log, para que las dos puntas hablen del mismo request.
        problem.Extensions["traceId"] = RequestFailureCapture.TraceIdOf(httpContext);
        if (exception is ValidationException validationException)
        {
            problem.Extensions["errors"] = validationException.Errors
                .GroupBy(error => ErrorKeyCasing.ToCamelCasePath(error.PropertyName), StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(error => error.ErrorMessage).ToArray());
        }
        else if (exception is IHasFieldErrors { FieldErrors.Count: > 0 } withFieldErrors)
        {
            // Spec 2026-10-08 (Integraciones): un error de dominio que marca un campo
            // (credentials_rejected → secrets.apiToken) viaja con el mismo mapa que el 422 de
            // FluentValidation, el único que el formulario sabe leer.
            // Las claves de un error de dominio también son nombres CLR a veces (`Variants[1].Code`): misma normalización, y dos que
            // colapsan juntan sus mensajes en orden.
            problem.Extensions["errors"] = withFieldErrors.FieldErrors
                .GroupBy(pair => ErrorKeyCasing.ToCamelCasePath(pair.Key), StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.SelectMany(pair => pair.Value).ToArray(),
                    StringComparer.Ordinal);
        }

        if (exception is IHasProblemExtensions withExtensions)
        {
            // TryAdd: un dato extra nunca reemplaza el contrato (code, traceId, errors).
            foreach (var (key, value) in withExtensions.ProblemExtensions)
            {
                problem.Extensions.TryAdd(key, value);
            }
        }

        await RecordAsync(httpContext, exception, status, code);

        httpContext.Response.StatusCode = status;
        if (exception is RequestRateLimitedException { RetryAfter: { } retryAfter })
        {
            httpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception
        });
    }

    /// <summary>
    /// Deja la falla en el log de la aplicacion (`platform.request_failures`), que es lo que la
    /// pantalla de Log lee despues.
    ///
    /// Se resuelve desde `RequestServices` y no por constructor porque este manejador es
    /// singleton --asi lo registra `AddExceptionHandler`-- y el puerto es scoped: inyectarlo
    /// arriba lo capturaria para toda la vida de la aplicacion, con el `DbContext` de la primera
    /// request adentro.
    ///
    /// Nunca deja que su propio problema escale: si el log no esta registrado --o falla al
    /// resolverse-- la respuesta de error al cliente sale igual. El puerto ya se traga sus
    /// errores de escritura; esto cubre el escalon de antes.
    /// </summary>
    private async Task RecordAsync(
        HttpContext httpContext,
        Exception exception,
        int status,
        string code)
    {
        if (!RequestFailureCapture.ShouldCapture(httpContext, status))
        {
            return;
        }

        try
        {
            var log = httpContext.RequestServices.GetService<IRequestFailureLog>();
            if (log is null)
            {
                return;
            }

            var clock = httpContext.RequestServices.GetRequiredService<IClock>();
            var failure = RequestFailureCapture.Describe(
                httpContext, exception, status, code, clock.UtcNow);

            // `CancellationToken.None` y no el del request: si la falla **fue** una cancelacion
            // --el navegador corto, se vencio el timeout--, ese token ya esta cancelado y pasarlo
            // dejaria sin registro justo el caso mas dificil de diagnosticar.
            await log.RecordAsync(failure, CancellationToken.None);

            // Para que RequestFailureLoggingMiddleware no la registre de nuevo cuando vea el
            // codigo de estado de error al volver.
            httpContext.Items[RequestFailureLoggingMiddleware.HandledKey] = true;
        }
        catch (Exception recordingException)
        {
            LogRecordingFailed(logger, recordingException);
        }
    }

    private static string DetailFor(Exception exception, int status) =>
        exception switch
        {
            ValidationException => ValidationDetail,
            BadHttpRequestException => UnreadableRequestDetail,
            _ => status == StatusCodes.Status500InternalServerError ? UnexpectedDetail : exception.Message
        };

    private static (int Status, string Title, string Code) MapException(
        Exception exception) =>
        exception switch
        {
            ResourceNotFoundException value =>
                (StatusCodes.Status404NotFound, "Resource not found", value.Code),
            RequestForbiddenException value =>
                (StatusCodes.Status403Forbidden, "Acceso denegado", value.Code),
            RequestUnauthorizedException value =>
                (StatusCodes.Status401Unauthorized, "Autenticación requerida", value.Code),
            ResourceConflictException value =>
                (StatusCodes.Status409Conflict, "Conflict", value.Code),
            ResourceGoneException value =>
                (StatusCodes.Status410Gone, "Gone", value.Code),
            RequestConcurrencyException value =>
                (StatusCodes.Status412PreconditionFailed, "Concurrency conflict", value.Code),
            PreconditionRequiredException value =>
                (StatusCodes.Status428PreconditionRequired, "Precondition required", value.Code),
            RequestRateLimitedException value =>
                (StatusCodes.Status429TooManyRequests, "Too many requests", value.Code),
            ServiceUnavailableException value =>
                (StatusCodes.Status503ServiceUnavailable, "Service unavailable", value.Code),
            UpstreamServiceException value =>
                (StatusCodes.Status502BadGateway, "Bad gateway", value.Code),
            ValidationException =>
                (StatusCodes.Status422UnprocessableEntity, "Datos no válidos", "validation.failed"),
            DomainException value =>
                (StatusCodes.Status422UnprocessableEntity, "Business rule failed", value.Code),
            // Lo que el binder no puede leer (un GUID mal formado, un JSON de otro tipo) y el cuerpo que corta Kestrel ya traen
            // su 4xx. En Development el binder lo lanza en vez de responderlo (ThrowOnBadRequest), y sin este caso salía como
            // 500. El código es el que RequestFailureCapture le pone a un 400 que no pasó por acá, como en producción.
            BadHttpRequestException value =>
                (value.StatusCode, "Bad request", "request.failed"),
            _ => (
                StatusCodes.Status500InternalServerError,
                "Unexpected server error",
                "server.unexpected")
        };
}
