using Microsoft.AspNetCore.Http;

namespace Bootstrapper;

/// <summary>
/// Toda respuesta de las rutas del comprador (<c>/api/v1/public/stores/{host}/buyer/…</c>) y de las páginas públicas por slug
/// (<see cref="PublicPagePaths"/>) lleva <c>Cache-Control: no-store</c>: tienen cuentas, sesiones, tokens y trámites. Va ANTES
/// del limitador, a propósito, para cubrir también lo que no llega al endpoint (el 429, el 401 de la clave, el 400 y
/// el 413 del cuerpo) y lo que sale por excepción. Se fija con <c>OnStarting</c> y no con un set directo: el manejador de excepciones
/// limpia la respuesta, y los callbacks corren al revés de como se registran, así que el de este middleware (registrado antes) es el
/// último en tocar la cabecera.
/// </summary>
public sealed class BuyerNoStoreMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        // El formulario público de Soporte también (plan fase 3, Global Constraints): sus respuestas llevan el radicado, el PIN recién
        // emitido y el estado de un trámite. Mismo motivo para ir antes del limitador: el 429, el 413 y el 404 también.
        // La página pública de las cotizaciones de proyecto (spec 2026-12-15 de envío) también: lleva la cotización del cliente y su token.
        if (PublicPagePaths.IsBuyer(context.Request.Path)
            || PublicPagePaths.IsTenantPublicPage(context.Request.Path))
        {
            context.Response.OnStarting(
                static state =>
                {
                    ((HttpResponse)state).Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                },
                context.Response);
        }

        return next(context);
    }
}
