using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Quotations.Application;

/// <summary>
/// El token del enlace de aprobación de una cotización de proyecto (spec 2026-12-15 de envío, D-1): 32 bytes aleatorios en base64url
/// (43 caracteres, sin relleno); sólo su SHA-256 se guarda (<c>project_approval_links.token_hash</c>). El token viaja una vez en el correo
/// y vuelve en el cuerpo de la API pública, nunca en una ruta, un log, un evento ni la auditoría. Mismo formato que
/// <c>SupportSurveyTokens</c>: 256 bits de azar no se adivinan, así que un hash rápido basta.
/// </summary>
public static class ProjectApprovalTokens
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
