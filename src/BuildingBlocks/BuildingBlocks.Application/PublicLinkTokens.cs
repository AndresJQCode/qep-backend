using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace BuildingBlocks.Application;

/// <summary>
/// El token de un enlace público que un módulo manda por correo y el cliente abre sin sesión (hoy el enlace de aprobación de una cotización
/// de proyecto, spec 2026-12-15 de envío, D-1; tarjeta 657, y el enlace de calificación de una encuesta de Soporte, tarjeta 684): 32 bytes
/// aleatorios en base64url (43 caracteres, sin relleno); sólo su SHA-256
/// se guarda. El token viaja una vez en el correo y vuelve en el cuerpo de la API pública, nunca en una ruta, un log, un evento ni la
/// auditoría. 256 bits de azar no se adivinan, así que un hash rápido basta. Es común para que
/// los módulos que emiten enlaces así no se referencien entre sí ni copien el código: el formato y el hash no cambian, porque los enlaces ya
/// enviados se buscan por ese hash.
/// </summary>
public static class PublicLinkTokens
{
    public const int TokenLength = 43;

    public static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>El hash que se guarda y con que se busca el enlace: SHA-256 del texto del token en UTF-8.</summary>
    public static byte[] HashOf(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return SHA256.HashData(Encoding.UTF8.GetBytes(token));
    }

    /// <summary>Un token con la forma de los que se emiten: 43 caracteres base64url. Uno que no la tiene no se busca.</summary>
    public static bool IsWellFormed(string? token) =>
        token is { Length: TokenLength } && token.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
