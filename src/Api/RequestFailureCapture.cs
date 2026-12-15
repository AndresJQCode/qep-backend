using System.Diagnostics;
using System.Security.Claims;
using Bootstrapper;
using Bootstrapper.Authentication;
using Modules.Store.Api;
using Modules.Platform.Application;
using Modules.Platform.Domain;

namespace Api;

/// <summary>
/// Levanta la falla de un request y la manda al log de la aplicación.
///
/// Vive pegado a <see cref="ApiExceptionHandler"/> porque ése es el único punto por el que pasan
/// **todas** las fallas de **todos** los módulos: cualquier otro lugar sería una copia por módulo
/// que alguien va a olvidar en el próximo endpoint.
///
/// **Sólo métodos que escriben.** Un `GET` que falla se reintenta recargando la pantalla y no
/// deja nada a medias; una escritura que falla es la que hay que poder explicar después. Además,
/// los `GET` son la mayoría del tráfico: guardarlos convertiría el log en una copia del access
/// log y enterraría lo que importa.
/// </summary>
internal static class RequestFailureCapture
{
    private static readonly string[] MutatingMethods =
        [HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete];

    /// <summary>
    /// Los webhooks quedan afuera (spec 2026-10-09 §11, «firma antes de la base»): son POST anónimos
    /// detrás de un limitador global, así que cada request falsificado (401, 413, 429) escribiría una
    /// fila — amplificación de escritura gratis para quien lo mande. La línea del log estructurado de
    /// <see cref="ApiExceptionHandler"/> se mantiene; sólo deja de guardarse la fila. Lo usan el
    /// manejador y <see cref="RequestFailureLoggingMiddleware"/>, así que la excepción cubre a los dos, y
    /// el prefijo es el mismo de la excepción de CSRF (<see cref="WebhookPaths"/>).
    ///
    /// La API externa (spec 2026-10-30 §6.4) tampoco guarda el 401 ni el 429: son el ruido anónimo de quien prueba claves
    /// inventadas o supera su cupo, y cada uno escribiría una fila gratis. Un 403, un 422 o un 502 de una clave legítima sí
    /// se guardan. <c>statusCode</c> llega por parámetro porque el manejador de excepciones decide antes de poner el código
    /// en la respuesta.
    ///
    /// Un llamador sin autenticar tampoco deja fila por sus 401/403/404/405 (spec 2026-12-11, ver
    /// <see cref="IsAnonymousNoise"/>): vale para todas las rutas, y los dos caminos que escriben filas pasan por aquí.
    /// </summary>
    public static bool ShouldCapture(HttpContext httpContext, int statusCode) =>
        MutatingMethods.Contains(httpContext.Request.Method, StringComparer.OrdinalIgnoreCase)
        && !IsAnonymousNoise(httpContext, statusCode)
        && !WebhookPaths.IsWebhook(httpContext.Request.Path)
        && !(ExternalApiPaths.IsExternal(httpContext.Request.Path)
            && statusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status429TooManyRequests)
        // La tienda pública es igual: un 401 (clave inventada) o un 429 es ruido anónimo que escribiría una fila gratis. La fila
        // nunca lleva headers, así que la clave presentada no se guarda en ningún caso.
        && !(StorefrontPaths.IsStorefront(httpContext.Request.Path)
            && statusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status429TooManyRequests)
        // El formulario público de Soporte (plan fase 3) también: es anónimo, y su 429 es el mismo ruido gratis.
        && !(SupportPublicPaths.IsSupportPublic(httpContext.Request.Path)
            && statusCode is StatusCodes.Status429TooManyRequests)
        // La página pública de las cotizaciones de proyecto (spec 2026-12-15 de envío) igual: su 429 es ruido anónimo gratis.
        && !(ProjectPublicPaths.IsProjectPublic(httpContext.Request.Path)
            && statusCode is StatusCodes.Status429TooManyRequests);

    /// <summary>
    /// El ruido que cualquiera provoca gratis (spec 2026-12-11): un request de un llamador **sin autenticar**
    /// (<c>User.Identity.IsAuthenticated</c> distinto de true en el momento de decidir) que termina en 401, 403, 404 o 405.
    /// Los escribe la tubería (CSRF, autenticación, enrutador) o un handler de una ruta pública, y quien llama elige la ruta
    /// y el resultado sin costo, así que cada uno escribiría una fila. La línea del log estructurado de
    /// <see cref="ApiExceptionHandler"/> se mantiene.
    ///
    /// «Anónimo» es la identidad autenticada, no el claim <c>qep_sub</c> ni una cookie o un header: una clave de API válida
    /// sí es autenticada, y quien manda ruido puede adjuntar cualquier cookie. El 403 entra porque la defensa CSRF responde
    /// antes de autenticar; un usuario con sesión cuyo frontend no manda <c>X-Qep-Client</c> pierde esa fila.
    ///
    /// **Pérdidas aceptadas** (revisión de la rama): además del 403 de CSRF, el 401 de una sesión de consola vencida o
    /// revocada, el login fallido del comprador (<c>LoginBuyer</c>) y el <c>POST /auth/session</c> con un Google inválido,
    /// que son 401 anónimos; el 429 y la línea de log de <see cref="ApiExceptionHandler"/> siguen.
    ///
    /// **La tienda no es anónima cuando trae la clave:** el BFF de la tienda y del comprador se autentica con la clave
    /// compartida de <c>StorefrontKeyFilter</c>, que no puebla <c>User</c>; el filtro deja una marca
    /// (<see cref="StorefrontClient.IsAuthenticatedClient"/>) y su 403/404 legítimo sigue guardándose. Sin la clave (el 401 del
    /// filtro, o una ruta inexistente) sigue siendo ruido. El formulario público de Soporte no tiene clave (sólo Turnstile),
    /// así que sigue anónimo.
    ///
    /// Los 400/413/415/422 anónimos (login, registro, invitaciones) y el 429 (el limitador corre antes de
    /// autenticar) se siguen guardando.
    /// </summary>
    private static bool IsAnonymousNoise(HttpContext httpContext, int statusCode) =>
        httpContext.User.Identity?.IsAuthenticated != true
        && !StorefrontClient.IsAuthenticatedClient(httpContext)
        && statusCode is StatusCodes.Status401Unauthorized
            or StatusCodes.Status403Forbidden
            or StatusCodes.Status404NotFound
            or StatusCodes.Status405MethodNotAllowed;

    /// <summary>
    /// Arma la fila. No la guarda: quien llama decide cuándo, y el puerto es el que se traga sus
    /// propios errores.
    /// </summary>
    public static RequestFailure Describe(
        HttpContext httpContext,
        Exception exception,
        int statusCode,
        string errorCode,
        DateTimeOffset occurredAt) =>
        RequestFailure.Create(
            RequestFailureId.New(),
            SubjectIdOf(httpContext),
            httpContext.Request.Method,
            // Sin el token de una invitación (SensitivePaths): la fila la lee la consola de operador.
            SensitivePaths.Mask(httpContext.Request.Path),
            statusCode,
            errorCode,
            exception.Message,
            // `ToString()` y no sólo el mensaje: trae el tipo, la pila y las internas. Un timeout
            // de `HttpClient` tiene un mensaje inútil ("A task was canceled") y una traza que dice
            // exactamente contra qué servicio se cayó.
            exception.ToString(),
            TraceIdOf(httpContext),
            occurredAt);

    /// <summary>
    /// La fila de una falla que no tuvo excepción: la que escriben la autenticación, la
    /// autorización, el enrutador o el limitador de tasa.
    ///
    /// No hay traza que guardar --nadie tiró-- y decirlo es mejor que dejar el campo vacío, que
    /// se lee como "se perdió". El código sintético existe para que estas filas se puedan filtrar
    /// igual que las demás: sin él, el desplegable de códigos no las alcanzaría.
    /// </summary>
    public static RequestFailure DescribeWithoutException(
        HttpContext httpContext,
        int statusCode,
        DateTimeOffset occurredAt) =>
        RequestFailure.Create(
            RequestFailureId.New(),
            SubjectIdOf(httpContext),
            httpContext.Request.Method,
            SensitivePaths.Mask(httpContext.Request.Path),
            statusCode,
            CodeForStatus(statusCode),
            DescriptionForStatus(statusCode),
            "La respuesta la produjo la tuberia de la API (autenticacion, autorizacion, " +
            "enrutamiento o limite de tasa), no un error de la aplicacion: no hay excepcion " +
            "ni traza que guardar.",
            TraceIdOf(httpContext),
            occurredAt);

    /// <summary>
    /// El identificador del request, **exactamente el mismo que recibe el cliente**.
    ///
    /// Tiene que ser esta cuenta y no <c>HttpContext.TraceIdentifier</c> a secas. La respuesta de
    /// error la escribe <c>ProblemDetailsService</c>, y su escritor por defecto pone en la
    /// extension `traceId` el id de la <see cref="Activity"/> en curso --formato W3C,
    /// `00-{trace}-{span}-01`-- y solo cae al de Kestrel (`0HNOE...:00000001`) si no hay
    /// actividad. Guardar el de Kestrel dejaba las dos puntas con identificadores distintos: el
    /// enlace "ver el detalle en el log" viajaba con uno y la fila estaba guardada con el otro,
    /// asi que el filtro no encontraba nada. Se copia la regla del framework para que coincidan
    /// gane quien gane.
    /// </summary>
    public static string TraceIdOf(HttpContext httpContext) =>
        Activity.Current?.Id ?? httpContext.TraceIdentifier;

    private static string CodeForStatus(int statusCode) => statusCode switch
    {
        StatusCodes.Status401Unauthorized => "request.unauthenticated",
        StatusCodes.Status403Forbidden => "request.forbidden",
        StatusCodes.Status404NotFound => "request.route_not_found",
        StatusCodes.Status405MethodNotAllowed => "request.method_not_allowed",
        StatusCodes.Status429TooManyRequests => "request.rate_limited",
        _ => "request.failed"
    };

    private static string DescriptionForStatus(int statusCode) => statusCode switch
    {
        StatusCodes.Status401Unauthorized =>
            "El request llego sin sesion valida.",
        StatusCodes.Status403Forbidden =>
            "El request fue rechazado por falta de permiso, por no coincidir el tenant activo " +
            "o por la defensa CSRF.",
        StatusCodes.Status404NotFound =>
            "Ninguna ruta de la API coincide con ese metodo y esa direccion.",
        StatusCodes.Status405MethodNotAllowed =>
            "La ruta existe pero no acepta ese metodo.",
        StatusCodes.Status429TooManyRequests =>
            "El request supero el limite de tasa.",
        _ => $"El request termino con {statusCode} sin excepcion."
    };

    /// <summary>
    /// El id interno de QEP, que es con el que se identifica a una persona en el resto del
    /// sistema. Null cuando la falla ocurrió antes de autenticar.
    /// </summary>
    private static Guid? SubjectIdOf(HttpContext httpContext) =>
        httpContext.User.FindFirstValue(QepClaimTypes.QepSubject) is { } subject &&
        Guid.TryParse(subject, out var subjectId)
            ? subjectId
            : null;
}
