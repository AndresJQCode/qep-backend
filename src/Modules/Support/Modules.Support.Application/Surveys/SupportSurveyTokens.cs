namespace Modules.Support.Application;

/// <summary>
/// Fase 4b (H19, owner 2026-11-16, Q-12): el enlace de calificación por correo. El token (formato, hash y forma válida) es el común de
/// <c>PublicLinkTokens</c>, de <c>BuildingBlocks.Application</c>; aquí sólo se arma la dirección que lo lleva. Sólo su SHA-256 se guarda
/// (<c>ticket_surveys.token_hash</c>, <c>UX_ticket_surveys_token</c>). El token viaja en el enlace del correo y, de vuelta, en el cuerpo
/// de la API pública, nunca en una ruta ni en un log.
/// </summary>
public static class SupportSurveyTokens
{
    /// <summary><c>{Support:PublicForm:BaseUrl}/{slug}/calificar?token={token}</c> (<c>calificar</c> es un slug reservado).</summary>
    public static Uri RatingUrl(ISupportPublicOptions options, string slug, string token)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Uri($"{options.BaseUrl}/{slug}/calificar?token={token}");
    }
}
