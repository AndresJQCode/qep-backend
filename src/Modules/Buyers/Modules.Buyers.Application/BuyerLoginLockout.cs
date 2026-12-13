using Modules.Buyers.Domain;

namespace Modules.Buyers.Application;

/// <summary>
/// Las constantes del bloqueo del login, como <c>BuyerAccount.UnverifiedRetention</c> y los cupos de <c>Program.cs</c>: no salen de
/// configuración. Hay dos contadores, ambos de ventana fija desde el primer intento. El del <b>par correo + IP</b> (5 en 15 minutos):
/// quien adivina contraseñas sólo se bloquea a sí mismo y el dueño entra desde la suya. El <b>tope por correo</b> (50 en una hora,
/// desde cualquier IP), que frena un ataque repartido entre muchas IPs. El intento que pasa de un tope queda bloqueado, aunque traiga
/// la contraseña correcta, hasta que la ventana vence.
/// </summary>
/// <remarks>
/// Por qué 50 por hora: un par da como mucho 20 intentos por hora (5 cada 15 minutos), así que una sola IP nunca llega al tope y hacen
/// falta al menos 3 para cruzarlo; un comprador honesto con casa, celular y oficina (3 × 5) no se acerca; y el ataque repartido queda
/// en 1 200 intentos por correo al día. Más alto deja adivinar más; más bajo deja que menos IPs bloqueen al dueño.
/// <para>
/// Una contraseña correcta limpia sólo el par de su IP: limpiar el tope del correo en cada ingreso le devolvería sus 50 intentos al
/// ataque repartido. El restablecimiento limpia el tope del correo y el par de la IP que restablece (los de otras IPs no se pueden
/// enumerar sin <c>SCAN</c> y vencen en 15 minutos).
/// </para>
/// </remarks>
public static class BuyerLoginLockout
{
    /// <summary>Intentos del par correo + IP en <see cref="Window"/>.</summary>
    public const int MaxFailures = 5;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>Intentos de un correo, desde cualquier IP, en <see cref="EmailWindow"/>.</summary>
    public const int EmailMaxAttempts = 50;

    public static readonly TimeSpan EmailWindow = TimeSpan.FromHours(1);

    /// <summary>
    /// El visitante de un intento sin IP declarada: cae en un balde compartido por correo, nunca falla abierto. El mismo literal
    /// de <c>StorefrontClient.VisitorIp</c>.
    /// </summary>
    public const string UnknownVisitor = "unknown";

    /// <summary>La parte del visitante de la clave del par: la IP declarada por el storefront o <see cref="UnknownVisitor"/>.</summary>
    public static string VisitorKeyOf(string? visitorIp) => string.IsNullOrWhiteSpace(visitorIp) ? UnknownVisitor : visitorIp;

    /// <summary>
    /// La clave del contador: el correo normalizado, o el texto recortado en minúsculas si no normaliza. Existe o no la cuenta, para
    /// que el 429 no delate qué correos están registrados.
    /// </summary>
    public static string KeyOf(string email)
    {
        var trimmed = (email ?? string.Empty).Trim();
        return BuyerEmail.TryNormalize(trimmed, out var normalized) ? normalized : trimmed.ToLowerInvariant();
    }
}
