using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;

namespace Modules.Tenancy.Api;

/// <summary>
/// El If-Match obligatorio de Tenancy: ajustes, logo y estado del tenant. 428 sin él. Acepta el mismo
/// formato que la SPA ya manda (<c>"7"</c>, también débil <c>W/"7"</c>).
/// </summary>
internal static class IfMatchHeader
{
    public static long RequireVersion(HttpContext httpContext)
    {
        if (!TryParseVersion(httpContext.Request.Headers.IfMatch, out var expectedVersion))
        {
            throw new PreconditionRequiredException(
                "precondition.if_match_required",
                "A valid If-Match header containing the loaded version is required.");
        }

        return expectedVersion;
    }

    /// <summary>
    /// El etag de una sección de <c>/settings</c> (spec 2026-11-30), opaco: <c>"abc"</c> o <c>W/"abc"</c>. 428 sin
    /// header o vacío. Un valor que no es el vigente (también una versión numérica) lo rechaza el handler con 412.
    /// </summary>
    public static string RequireETag(HttpContext httpContext)
    {
        var etag = Normalize(httpContext.Request.Headers.IfMatch);
        if (string.IsNullOrEmpty(etag))
        {
            throw new PreconditionRequiredException(
                "precondition.if_match_required",
                "A valid If-Match header containing the loaded section etag is required.");
        }

        return etag;
    }

    private static bool TryParseVersion(string? etag, out long version)
    {
        version = 0;
        var normalized = Normalize(etag);
        return normalized is not null && long.TryParse(normalized, out version) && version > 0;
    }

    private static string? Normalize(string? etag)
    {
        if (string.IsNullOrWhiteSpace(etag))
        {
            return null;
        }

        var normalized = etag.Trim();
        if (normalized.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..].Trim();
        }

        return normalized.Trim('"');
    }
}
