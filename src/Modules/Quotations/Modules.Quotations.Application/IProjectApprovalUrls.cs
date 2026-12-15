namespace Modules.Quotations.Application;

/// <summary>
/// La dirección del enlace de aprobación de una cotización de proyecto: <c>{Notifications:AppBaseUrl}/cotizacion/{tenantSlug}#token=…</c>
/// (spec 2026-12-15 de envío). El slug y el token van escapados. Adaptador en Bootstrapper sobre Notifications: Cotizaciones no ve la
/// configuración de la base de la SPA.
/// </summary>
public interface IProjectApprovalUrls
{
    Uri Compose(string tenantSlug, string token);
}
