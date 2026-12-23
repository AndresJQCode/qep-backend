using Microsoft.Extensions.Options;
using Modules.Notifications.Infrastructure;
using Modules.Projects.Infrastructure;

namespace Bootstrapper.UnitTests;

/// <summary>La dirección de la página pública de la prefactura (spec 2026-12-23, tarjeta 659): no hay enlace mientras la opción esté apagada.</summary>
public sealed class ProjectPreInvoiceUrlsTests
{
    [Fact]
    public void WithoutThePageThereIsNoLink()
    {
        Assert.Null(Urls(publicLinks: false).Compose("acme", () => "abc"));
        Assert.Equal(
            "https://app.example.com/prefactura/acme#token=abc",
            Urls(publicLinks: true).Compose("acme", () => "abc")?.AbsoluteUri);
    }

    [Fact]
    public void WithoutThePageNoTokenIsAskedFor()
    {
        var asked = false;

        Urls(publicLinks: false).Compose("acme", () =>
        {
            asked = true;
            return "abc";
        });

        Assert.False(asked);
    }

    private static ProjectPreInvoiceUrls Urls(bool publicLinks) =>
        new(
            Options.Create(new ProjectsPreInvoiceOptions { PublicLinks = publicLinks }),
            Options.Create(new NotificationsOptions { AppBaseUrl = "https://app.example.com/" }));
}
