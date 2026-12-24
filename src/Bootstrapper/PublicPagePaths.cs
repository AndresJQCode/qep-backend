using Microsoft.AspNetCore.Http;

namespace Bootstrapper;

/// <summary>
/// Las rutas públicas que comparten excepciones en varios puntos de la tubería, en un solo lugar para que agregar una página no
/// obligue a tocar cada uno: el <c>no-store</c> (<see cref="BuyerNoStoreMiddleware"/>), el log de fallas
/// (<c>RequestFailureCapture</c>) y el <c>Retry-After</c> del 429 (<c>ExternalRateLimitRejection</c>). La excepción de CSRF no sale
/// de aquí: es sólo del formulario de Soporte (<see cref="SupportPublicPaths"/>). Misma regla que <see cref="StorefrontPaths"/>:
/// ordinal y con la barra final.
/// </summary>
public static class PublicPagePaths
{
    private const string BuyerSegment = "buyer";

    // La próxima página pública por slug es una línea aquí.
    private static readonly string[] TenantPagePrefixes = [SupportPublicPaths.Prefix, ProjectPublicPaths.Prefix];

    /// <summary>
    /// Las páginas públicas por slug del espacio de trabajo, anónimas y sin clave de tienda: el formulario de Soporte, la cotización
    /// de proyecto y la prefactura de un cobro.
    /// </summary>
    public static bool IsTenantPublicPage(PathString path) =>
        path.Value is { } value
        && Array.Exists(TenantPagePrefixes, prefix => value.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Las rutas del comprador: <c>/api/v1/public/stores/{host}/buyer</c> y <c>/buyer/…</c>.</summary>
    public static bool IsBuyer(PathString path)
    {
        if (!StorefrontPaths.IsStorefront(path))
        {
            return false;
        }

        var rest = path.Value!.AsSpan(StorefrontPaths.Prefix.Length);
        var slash = rest.IndexOf('/');
        if (slash <= 0)
        {
            return false;
        }

        var afterHost = rest[(slash + 1)..];
        return afterHost.StartsWith(BuyerSegment, StringComparison.Ordinal)
            && (afterHost.Length == BuyerSegment.Length || afterHost[BuyerSegment.Length] == '/');
    }
}
