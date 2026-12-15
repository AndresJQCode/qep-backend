using BuildingBlocks.Application;

namespace Modules.Quotations.Api;

/// <summary>
/// La lectura de <c>If-Match</c> de las rutas que guardan con la versión que la pantalla cargó (spec 2026-12-15 §2). Salió de
/// <c>QuotationEndpoints</c>, donde estaba copiada, para que las rutas de la cotización de proyecto no sumen una copia más. Este
/// proyecto no puede referenciar Api, donde vive <c>RoleEndpoints.TryParseVersion</c>.
/// </summary>
internal static class QuotationsIfMatch
{
    /// <summary>Acepta <c>"3"</c>, <c>3</c> y <c>W/"3"</c>; una versión que no es un entero mayor que cero no es válida.</summary>
    public static bool TryParse(string? etag, out long version)
    {
        version = 0;
        if (string.IsNullOrWhiteSpace(etag))
        {
            return false;
        }

        var normalized = etag.Trim();
        if (normalized.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..].Trim();
        }

        normalized = normalized.Trim('"');
        return long.TryParse(normalized, out version) && version > 0;
    }

    /// <summary>La versión que exige la ruta: sin un <c>If-Match</c> válido es <c>428 precondition.if_match_required</c>.</summary>
    public static long Require(string? etag, string what) =>
        TryParse(etag, out var version)
            ? version
            : throw new PreconditionRequiredException(
                "precondition.if_match_required",
                $"A valid If-Match header containing the loaded {what} version is required.");
}
