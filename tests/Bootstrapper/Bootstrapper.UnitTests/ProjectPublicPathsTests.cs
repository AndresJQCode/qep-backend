using Microsoft.AspNetCore.Http;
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
        Assert.True(ProjectPublicPaths.IsProjectPublic(new PathString("/api/v1/public/projects/mi-empresa/quotation/lookup")));
    }

    [Theory]
    [InlineData("/api/v1/public/projects")]
    [InlineData("/api/v1/public/projectsx/a/quotation/lookup")]
    [InlineData("/API/v1/public/projects/a/quotation/lookup")]
    [InlineData("/api/v1/tenants/x/projects/quotations")]
    [InlineData("/api/v1/public/support/a/form")]
    public void ANearMissIsNotThePublicGroup(string path) =>
        Assert.False(ProjectPublicPaths.IsProjectPublic(new PathString(path)));
}
