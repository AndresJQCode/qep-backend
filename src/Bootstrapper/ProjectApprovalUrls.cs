using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>
/// <see cref="IProjectApprovalUrls"/> con <see cref="AccountLinks.ProjectQuotationApproval"/> sobre <c>Notifications:AppBaseUrl</c>
/// (spec 2026-12-15 de envío): la página sin sesión de la SPA, sin una variable propia que el pipeline tenga que dar de alta.
/// </summary>
internal sealed class ProjectApprovalUrls(IOptions<NotificationsOptions> options) : IProjectApprovalUrls
{
    public Uri Compose(string tenantSlug, string token) =>
        new(AccountLinks.ProjectQuotationApproval(options.Value.AppBaseUrl, tenantSlug, token));
}
