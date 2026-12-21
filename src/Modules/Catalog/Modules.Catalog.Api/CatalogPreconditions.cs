using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;

namespace Modules.Catalog.Api;

/// <summary>
/// La lectura del <c>If-Match</c> de los endpoints de Catalog: una sola para todas sus clases. Cada endpoint pasa su propio mensaje del 428
/// (nombra el recurso que la pantalla cargó) y el 0 no vale: el recurso ya existe. El status sale del mapeo central de
/// <c>ApiExceptionHandler</c>.
/// </summary>
internal static class CatalogPreconditions
{
    public static long RequireVersion(HttpContext httpContext, string message) =>
        IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, message);
}
