using System.Security.Claims;
using Api;
using Microsoft.AspNetCore.Http;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Spec 2026-10-09 §11, «firma antes de la base»: un POST anónimo rechazado al webhook no escribe
/// fila en <c>platform.request_failures</c>; el resto de las escrituras sí. Spec 2026-12-11 (ruido anónimo): un llamador
/// sin autenticar tampoco deja fila por sus 401/403/404/405.</summary>
public sealed class RequestFailureCaptureTests
{
    private static bool ShouldCapture(
        string method,
        string path,
        int statusCode = StatusCodes.Status422UnprocessableEntity,
        bool authenticated = true,
        bool storefrontKey = false)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        if (storefrontKey)
        {
            Modules.Store.Api.StorefrontClient.MarkAuthenticated(context);
        }

        if (authenticated)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "caller")], "Test"));
        }

        return RequestFailureCapture.ShouldCapture(context, statusCode);
    }

    [Theory]
    [InlineData("/api/webhooks/whatsapp")]
    [InlineData("/api/webhooks/other")]
    public void TheWebhookPrefixIsNotCaptured(string path) =>
        Assert.False(ShouldCapture("POST", path));

    [Theory]
    [InlineData("/api/v1/tenants/x/messaging/conversations")]
    [InlineData("/api/webhooksx")]
    [InlineData("/API/webhooks/whatsapp")]
    public void OtherWritesAreStillCaptured(string path) =>
        Assert.True(ShouldCapture("POST", path));

    [Fact]
    public void ReadsAreNotCaptured() =>
        Assert.False(ShouldCapture("GET", "/api/v1/tenants/x/messaging/conversations"));

    // Spec 2026-10-30 §6.4: en la API externa el 401 (clave inventada) y el 429 (límite) son ruido anónimo que no debe
    // escribir filas; el 403, el 422 y el 502 son fallas de una clave legítima (autenticada) y sí.
    [Theory]
    [InlineData(401, false)]
    [InlineData(429, false)]
    [InlineData(403, true)]
    [InlineData(422, true)]
    [InlineData(502, true)]
    public void TheExternalApiOnlySkipsAnonymousNoise(int status, bool expected) =>
        Assert.Equal(expected, ShouldCapture("POST", "/api/v1/external/whatsapp/messages", status));

    [Fact]
    public void AnInternal401IsStillCaptured() =>
        Assert.True(ShouldCapture("POST", "/api/v1/tenants/x/settings", 401));

    [Fact]
    public void TheExternalPrefixIsOrdinalAndNeedsItsSlash() =>
        Assert.True(ShouldCapture("POST", "/api/v1/externalx", 401));

    // Spec 2026-12-11 D-2: sin usuario autenticado, 401/403/404/405 son ruido que quien llama provoca gratis.
    [Theory]
    [InlineData("POST", 401)]
    [InlineData("POST", 403)]
    [InlineData("POST", 404)]
    [InlineData("POST", 405)]
    [InlineData("PUT", 401)]
    [InlineData("PUT", 403)]
    [InlineData("PUT", 404)]
    [InlineData("PUT", 405)]
    [InlineData("DELETE", 401)]
    [InlineData("DELETE", 403)]
    [InlineData("DELETE", 404)]
    [InlineData("DELETE", 405)]
    public void AnAnonymousCallerIsNotCapturedForAccessAndRoutingNoise(string method, int status) =>
        Assert.False(ShouldCapture(
            method, "/api/v1/tenants/6f0c1d3e-8f6b-4a53-9d6a-0d3a5e1f7b21/no-existe", status, authenticated: false));

    [Theory]
    [InlineData("POST", 401)]
    [InlineData("POST", 403)]
    [InlineData("POST", 404)]
    [InlineData("POST", 405)]
    [InlineData("PUT", 401)]
    [InlineData("PUT", 403)]
    [InlineData("PUT", 404)]
    [InlineData("PUT", 405)]
    [InlineData("DELETE", 401)]
    [InlineData("DELETE", 403)]
    [InlineData("DELETE", 404)]
    [InlineData("DELETE", 405)]
    public void AnAuthenticatedCallerIsStillCapturedForTheSameStatuses(string method, int status) =>
        Assert.True(ShouldCapture(
            method, "/api/v1/tenants/6f0c1d3e-8f6b-4a53-9d6a-0d3a5e1f7b21/no-existe", status, authenticated: true));

    // Spec 2026-12-11 D-2: las rutas públicas (login, registro, invitaciones) sí necesitan su 400/422 para depurar.
    [Theory]
    [InlineData(400)]
    [InlineData(413)]
    [InlineData(415)]
    [InlineData(422)]
    [InlineData(500)]
    public void AnAnonymousCallerIsStillCapturedForFormAndServerFailures(int status) =>
        Assert.True(ShouldCapture("POST", "/api/v1/auth/register", status, authenticated: false));

    // Revisión de la rama: el BFF de la tienda se autentica con la clave compartida (StorefrontKeyFilter), que no puebla User. Con
    // la clave válida su 403/404 legítimo se guarda; sin ella (ruta inexistente) sigue siendo ruido anónimo.
    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public void AStorefrontCallThatPassedTheKeyIsNotAnonymous(int status) =>
        Assert.True(ShouldCapture(
            "POST", "/api/v1/public/stores/mitienda/orders", status, authenticated: false, storefrontKey: true));

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public void AStorefrontPathWithoutTheKeyIsStillAnonymousNoise(int status) =>
        Assert.False(ShouldCapture(
            "POST", "/api/v1/public/stores/mitienda/no-existe", status, authenticated: false));

    // Las páginas públicas por slug (formulario de Soporte y cotización de proyecto): su 429 anónimo es ruido gratis; un 422 sí se
    // guarda para depurar.
    [Theory]
    [InlineData("/api/v1/public/support/x/form", 429, false)]
    [InlineData("/api/v1/public/projects/x/quotation/approve", 429, false)]
    [InlineData("/api/v1/public/support/x/form", 422, true)]
    [InlineData("/api/v1/public/projects/x/quotation/approve", 422, true)]
    public void ThePublicPagesKeepNoRowForTheir429(string path, int status, bool expected) =>
        Assert.Equal(expected, ShouldCapture("POST", path, status, authenticated: false));

    // Spec 2026-12-11 D-2: el limitador corre antes de autenticar; su 429 de un usuario con sesión también llega «anónimo».
    [Fact]
    public void AnAnonymousRateLimitIsStillCapturedOutsideTheExcludedSurfaces() =>
        Assert.True(ShouldCapture("POST", "/api/v1/tenants/x/messaging/conversations", 429, authenticated: false));
}
