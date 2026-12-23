namespace Modules.Siigo.Application;

/// <summary>
/// Lo que Siigo enmascara en el <c>curl</c> de una llamada fallida: la única fuente de <c>SiigoCurl</c> y de lo que el adaptador de Siigo
/// declara a Facturación electrónica (spec 2026-12-16, CA-2).
/// </summary>
public static class SiigoCallFailureMasks
{
    public const string AuthorizationHeader = "Authorization";
    public const string TokenPlaceholder = "Bearer <TOKEN>";
    public const string AccessKeyField = "access_key";
    public const string AccessKeyPlaceholder = "<ACCESS_KEY>";
}
