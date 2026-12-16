using Microsoft.AspNetCore.Http;

namespace Bootstrapper.UnitTests;

/// <summary>
/// La única fuente de las páginas públicas por slug (formulario de Soporte y cotización de proyecto) y de las rutas del comprador: de
/// ella cuelgan el <c>no-store</c>, el <c>Retry-After</c> del 429 y el log de fallas. Los casi-aciertos cuidan que la regla siga siendo
/// ordinal y con la barra final; los de Soporte viven en <see cref="SupportPublicPathsTests"/>, porque su prefijo también gobierna CSRF.
/// </summary>
public sealed class PublicPagePathsTests
{
    [Theory]
    [InlineData("/api/v1/public/support/mi-empresa/form", true)]
    [InlineData("/api/v1/public/projects/mi-empresa/quotation/lookup", true)]
    [InlineData("/api/v1/public/stores/x/buyer/session", false)]
    [InlineData("/api/v1/public/projects", false)]
    [InlineData("/api/v1/public/projectsx/mi-empresa/quotation/lookup", false)]
    [InlineData("/API/v1/public/projects/mi-empresa/quotation/lookup", false)]
    [InlineData("/api/v1/tenants/x/projects/quotations", false)]
    public void TheTenantPublicPagesAreSupportAndProjects(string path, bool expected) =>
        Assert.Equal(expected, PublicPagePaths.IsTenantPublicPage(new PathString(path)));

    [Theory]
    [InlineData("/api/v1/public/stores/acme/buyer", true)]
    [InlineData("/api/v1/public/stores/acme/buyer/orders", true)]
    [InlineData("/api/v1/public/stores/acme/buyers", false)]
    [InlineData("/api/v1/public/stores/acme/orders", false)]
    [InlineData("/api/v1/public/stores/buyer", false)]
    [InlineData("/api/v1/public/support/acme/form", false)]
    public void TheBuyerRoutesAreTheStorefrontBuyerOnes(string path, bool expected) =>
        Assert.Equal(expected, PublicPagePaths.IsBuyer(new PathString(path)));
}
