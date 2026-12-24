using Modules.Projects.Api;
using Modules.Quotations.Api;

namespace Bootstrapper.UnitTests;

/// <summary>
/// El prefijo de la página pública de las cotizaciones de proyecto vive dos veces (spec 2026-12-15 de envío, D-6): en Bootstrapper, para
/// el <c>no-store</c>, el <c>Retry-After</c> del 429 y el log de fallas, y en <c>PublicProjectQuotationEndpoints</c>, que es el grupo de
/// verdad. Bootstrapper no referencia los <c>.Api</c>, así que esta prueba —que sí ve los dos— es la que impide que se separen.
/// </summary>
public sealed class ProjectPublicPathsTests
{
    [Fact]
    public void ThePrefixMatchesThePublicGroup()
    {
        Assert.Equal(ProjectPublicPaths.Prefix + "{tenantSlug}", PublicProjectQuotationEndpoints.GroupPattern);
    }

    [Fact]
    public void ThePreInvoiceGroupIsUnderThePublicPrefix()
    {
        Assert.StartsWith(ProjectPublicPaths.Prefix, PublicProjectPreInvoiceEndpoints.GroupPattern, StringComparison.Ordinal);
    }
}
