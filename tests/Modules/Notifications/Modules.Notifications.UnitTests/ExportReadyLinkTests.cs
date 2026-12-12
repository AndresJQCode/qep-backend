using System.Text.Json;
using Modules.Notifications.Application;

namespace Modules.Notifications.UnitTests;

/// <summary>
/// Spec 2026-12-12: el correo y la campana de una exportación lista llevan el enlace a la pantalla de la SPA, que pide
/// <c>download-url</c> con la sesión de quien lo abre; la URL prefirmada de R2 ya no viaja en el evento.
/// </summary>
public sealed class ExportReadyLinkTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid FileId = Guid.Parse("01900000-0000-7000-8000-0000000000f1");

    private const string Expected =
        "https://qep.example/exports/01900000-0000-7000-8000-0000000000f1?tenantId=01900000-0000-7000-8000-000000000001";

    [Theory]
    [InlineData("https://qep.example")]
    [InlineData("https://qep.example/")]
    public void TheExportLinkIsTheAppBaseUrlTheFileIdAndTheTenant(string appBaseUrl) =>
        Assert.Equal(Expected, AccountLinks.ExportDownload(appBaseUrl, TenantId, FileId));

    [Fact]
    public void APayloadWithFileIdResolvesToTheAppLink()
    {
        using var document = JsonDocument.Parse(
            $$"""{"tenantId":"{{TenantId}}","fileId":"{{FileId}}","downloadUrl":"https://r2.test/x?X-Amz-Signature=abc"}""");

        Assert.Equal(Expected, ExportReadyLink.Resolve(document.RootElement, "https://qep.example"));
    }

    // Los mensajes encolados antes del cambio, y los de Quotations, traen la URL prefirmada y ningún fileId.
    [Fact]
    public void ALegacyPayloadWithoutFileIdKeepsItsDownloadUrl()
    {
        using var document = JsonDocument.Parse(
            $$"""{"tenantId":"{{TenantId}}","downloadUrl":"https://r2.test/x?X-Amz-Signature=abc"}""");

        Assert.Equal("https://r2.test/x?X-Amz-Signature=abc", ExportReadyLink.Resolve(document.RootElement, "https://qep.example"));
    }

    [Fact]
    public void APayloadWithNeitherResolvesToEmpty()
    {
        using var document = JsonDocument.Parse($$"""{"tenantId":"{{TenantId}}"}""");

        Assert.Equal(string.Empty, ExportReadyLink.Resolve(document.RootElement, "https://qep.example"));
    }
}
