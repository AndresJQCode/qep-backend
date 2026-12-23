namespace Qep.Testing;

/// <summary>
/// Un token de enlace público ya emitido y su SHA-256, escritos a mano: la única copia del par. Las pruebas que lo usan
/// (<c>PublicLinkTokensTests</c>, la de aprobación de proyectos de Cotizaciones y la de encuestas de Soporte) prueban que un enlace
/// enviado antes de unificar el código sigue abriendo, así que el valor esperado no puede salir de <c>PublicLinkTokens</c>.
/// Los literales se calcularon fuera del código de QEP (Python): los bytes <c>0xE0</c> a <c>0xFF</c> en base64url, y su SHA-256 en hex.
/// </summary>
internal static class IssuedPublicLinkToken
{
    public const string Token = "4OHi4-Tl5ufo6err7O3u7_Dx8vP09fb3-Pn6-_z9_v8";

    public const string TokenSha256 = "d90bad97384181273203dd0f8cc30e16a817bef7a51b026eb6bf0a7fcba3312a";
}
