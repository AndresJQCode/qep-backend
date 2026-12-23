using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure;
using Modules.Projects.Application;
using Modules.Projects.Infrastructure;

namespace Bootstrapper;

/// <summary>
/// <see cref="IProjectPreInvoiceUrls"/> con <see cref="AccountLinks.ProjectPreInvoice"/> sobre <c>Notifications:AppBaseUrl</c>, sólo si
/// <c>Projects:PreInvoices:PublicLinks</c> está encendida: mientras la página no esté desplegada, el correo no lleva enlace (spec 2026-12-23,
/// tarjeta 659).
/// </summary>
internal sealed class ProjectPreInvoiceUrls(
    IOptions<ProjectsPreInvoiceOptions> preInvoices, IOptions<NotificationsOptions> notifications) : IProjectPreInvoiceUrls
{
    public Uri? Compose(string tenantSlug, Func<string> newToken)
    {
        ArgumentNullException.ThrowIfNull(newToken);
        return preInvoices.Value.PublicLinks
            ? new Uri(AccountLinks.ProjectPreInvoice(notifications.Value.AppBaseUrl, tenantSlug, newToken()))
            : null;
    }
}
