using System.Globalization;

namespace BuildingBlocks.Application;

/// <summary>
/// Si el 0 vale como versión cargada (el recurso que todavía no tiene fila). Cada llamada lo dice: no hay valor por defecto, para que
/// la regla de cada módulo se lea en su sitio y no se esconda en un parámetro opcional.
/// </summary>
public enum IfMatchZero
{
    Rejected,
    Accepted,
}

/// <summary>
/// La única lectura del <c>If-Match</c> del repo (tarjeta 585). Recibe el texto del header, no <c>HttpContext</c>, para que la usen
/// también los handlers de Application (Hr, Payroll, Scheduling) en el mismo punto donde hoy leen el crudo, después de autorizar.
/// El mensaje del 428 lo pone siempre quien llama: cada módulo conserva el suyo. El status sale del mapeo central de
/// <c>ApiExceptionHandler</c>; aquí nunca se arma un 428 a mano.
/// </summary>
public static class IfMatchPrecondition
{
    private const string Code = "precondition.if_match_required";

    /// <summary>
    /// La versión del If-Match. Acepta <c>"7"</c>, <c>7</c>, <c>W/"7"</c> y <c>w/"7"</c>, con espacios alrededor. Sin header, vacío, no
    /// entero, negativo, varios valores o el 0 con <see cref="IfMatchZero.Rejected"/>: 428 con <paramref name="message"/>.
    /// </summary>
    public static long RequireVersion(string? ifMatch, IfMatchZero zero, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        var normalized = Normalize(ifMatch);
        if (normalized is not null
            && long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version)
            && (version > 0 || (version == 0 && zero == IfMatchZero.Accepted)))
        {
            return version;
        }

        throw new PreconditionRequiredException(Code, message);
    }

    /// <summary>
    /// El ETag opaco del If-Match, sin <c>W/</c> ni comillas. Sin header o vacío tras normalizar: 428 con <paramref name="message"/>.
    /// Si el valor es el vigente lo decide quien llama (412).
    /// </summary>
    public static string RequireOpaque(string? ifMatch, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        var normalized = Normalize(ifMatch);
        return string.IsNullOrEmpty(normalized) ? throw new PreconditionRequiredException(Code, message) : normalized;
    }

    private static string? Normalize(string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch))
        {
            return null;
        }

        var normalized = ifMatch.Trim();
        if (normalized.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..].Trim();
        }

        return normalized.Trim('"');
    }
}
