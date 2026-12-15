using Microsoft.AspNetCore.Http;

namespace Bootstrapper;

/// <summary>
/// El prefijo de la página pública de las cotizaciones de proyecto (spec 2026-12-15 de envío, D-6), en un solo lugar para las
/// excepciones que cuelgan de él: el <c>no-store</c> (<see cref="BuyerNoStoreMiddleware"/>), el log de fallas
/// (<c>RequestFailureCapture</c>) y el <c>Retry-After</c> del 429. Sin excepción de CSRF: la página vive en la SPA y manda
/// <c>X-Qep-Client</c>. Misma regla que <see cref="SupportPublicPaths"/>: ordinal y con la barra final, así que
/// <c>/api/v1/public/projectsx/…</c> y <c>/API/v1/public/projects/…</c> no entran. Duplica el patrón del grupo de
/// <c>PublicProjectQuotationEndpoints</c> porque Bootstrapper no referencia los <c>.Api</c>: <c>ProjectPublicPathsTests</c> los ata.
/// </summary>
public static class ProjectPublicPaths
{
    public const string Prefix = "/api/v1/public/projects/";

    public static bool IsProjectPublic(PathString path) =>
        path.Value?.StartsWith(Prefix, StringComparison.Ordinal) == true;
}
