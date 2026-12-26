using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Autorización transversal (spec 2026-12-11): todo endpoint del host real declara su autorización, y el conjunto de los
/// anónimos es exactamente <see cref="AllowList"/>. La política de respaldo sólo exige un usuario autenticado, no tenant ni
/// permiso; esta prueba obliga a declararlos, y a que todo anónimo nuevo pase por la lista, donde se ve en el diff. Sólo lee los
/// metadatos de los endpoints: no hace ninguna llamada.
/// </summary>
public sealed class EndpointAuthorizationTests(SharedTenancyHost host) : IClassFixture<SharedTenancyHost>
{
    // "<MÉTODO> <patrón de ruta>" → por qué es anónimo. Cada fila se escribe a mano: un prefijo aceptaría en silencio el próximo
    // anónimo de su grupo. Un endpoint sin método se anota "* <patrón>".
    private static readonly IReadOnlyDictionary<string, string> AllowList = new Dictionary<string, string>
    {
        // src/Api/Program.cs: documentación de la API y liveness. El kubelet no manda credenciales.
        ["GET /openapi/{documentName}.json"] = "OpenAPI document: the deployed API documents itself, rate limited by IP",
        ["GET /scalar/v1/{documentName?}"] = "Scalar reference page: documents the API, rate limited by IP",
        ["GET /scalar/v1/scalar.js"] = "Scalar reference asset",
        ["GET /scalar/v1/scalar.aspnetcore.js"] = "Scalar reference asset",
        ["GET /scalar/v1/favicon.svg"] = "Scalar reference asset",
        ["GET /health/live"] = "Liveness probe: the kubelet sends no credentials",

        // src/Bootstrapper/Health/QepHealthChecks.cs.
        ["* /health/ready"] = "Readiness probe: the kubelet sends no credentials (k8s/prod-deployment.yaml)",

        // src/Api/VersionEndpoints.cs, RegistrationEndpoints.cs, PasswordAuthEndpoints.cs: antes de tener sesión.
        ["GET /api/v1/version"] = "Which build runs in the pod, readable when login may be broken",
        ["GET /api/v1/auth/registration-policy"] = "The sign-up form reads it before there is a session",
        ["POST /api/v1/auth/password/register-tenant"] = "Tenant sign-up with a password, before there is a session",
        ["POST /api/v1/auth/email/verify"] = "Email verification from the link in the mail, before there is a session",
        ["POST /api/v1/auth/password/login"] = "Password login: it creates the session",
        ["POST /api/v1/auth/password/forgot"] = "Password recovery request, before there is a session",
        ["POST /api/v1/auth/password/reset"] = "Password reset from the link in the mail, before there is a session",

        // src/Api/InvitationEndpoints.cs, WholesaleInvitationEndpoints.cs: el invitado no tiene sesión; el token es la credencial.
        ["GET /api/v1/invitations/{token}"] = "Invitation preview; the token is the credential",
        ["POST /api/v1/invitations/{token}/accept-with-password"] = "Accepts an invitation creating the account; the token is the credential",
        ["GET /api/v1/wholesale-invitations/{token}"] = "Wholesale invitation preview; the token is the credential",
        ["POST /api/v1/wholesale-invitations/{token}/email-code"] = "Sends the wholesale invitee a verification code; the token is the credential",
        ["POST /api/v1/wholesale-invitations/{token}/session-with-password"] = "Wholesale invitee session with a password; the token is the credential",

        // src/Modules/Integrations/Modules.Integrations.Api/IntegrationsEndpoints.cs: la instalación de Shopify llega desde Shopify.
        ["POST /api/v1/integrations/shopify/install/start"] = "Shopify app install, started from Shopify without a session",
        ["POST /api/v1/integrations/shopify/install/complete"] = "Shopify app install callback: the SPA calls it after the Shopify redirect, before there is a session",

        // Webhooks: los firma el proveedor, no tienen sesión; cada handler valida la firma.
        ["GET /api/webhooks/whatsapp"] = "Meta webhook verification challenge",
        ["POST /api/webhooks/whatsapp"] = "Meta webhook delivery, signature checked by the handler",
        ["GET /api/webhooks/instagram"] = "Meta webhook verification challenge",
        ["POST /api/webhooks/instagram"] = "Meta webhook delivery, signature checked by the handler",
        ["POST /api/webhooks/shopify"] = "Shopify webhook delivery, signature checked by the handler",

        // src/Modules/Store/Modules.Store.Api/PublicStoreEndpoints.cs: la tienda pública, tras StorefrontKeyFilter.
        ["GET /api/v1/public/stores/{host}/"] = "Public store: the store itself",
        ["GET /api/v1/public/stores/{host}/categories"] = "Public store: categories",
        ["GET /api/v1/public/stores/{host}/products"] = "Public store: product list",
        ["GET /api/v1/public/stores/{host}/products/{productId:guid}"] = "Public store: product detail",
        ["GET /api/v1/public/stores/{host}/geography/departments"] = "Public store: departments for the checkout form",
        ["GET /api/v1/public/stores/{host}/geography/departments/{departmentId:guid}/cities"] = "Public store: cities for the checkout form",
        ["POST /api/v1/public/stores/{host}/cart/quote"] = "Public store: cart quote",
        ["POST /api/v1/public/stores/{host}/order-requests"] = "Public store: order request from the storefront",

        // src/Modules/Buyers/Modules.Buyers.Api/PublicBuyerEndpoints.cs: el comprador; la sesión la valida el handler, no el esquema.
        ["POST /api/v1/public/stores/{host}/buyer/register"] = "Buyer sign-up, before there is a buyer session",
        ["POST /api/v1/public/stores/{host}/buyer/session"] = "Buyer login: it creates the buyer session",
        ["GET /api/v1/public/stores/{host}/buyer/session"] = "Buyer session read; the handler validates the buyer session",
        ["DELETE /api/v1/public/stores/{host}/buyer/session"] = "Buyer logout; the handler validates the buyer session",
        ["POST /api/v1/public/stores/{host}/buyer/email/verify"] = "Buyer email verification from the link in the mail",
        ["POST /api/v1/public/stores/{host}/buyer/email/resend"] = "Buyer email verification resend",
        ["POST /api/v1/public/stores/{host}/buyer/password/forgot"] = "Buyer password recovery request",
        ["POST /api/v1/public/stores/{host}/buyer/password/reset"] = "Buyer password reset from the link in the mail",
        ["POST /api/v1/public/stores/{host}/buyer/password"] = "Buyer password change; the handler validates the buyer session",
        ["PUT /api/v1/public/stores/{host}/buyer/profile"] = "Buyer profile edit; the handler validates the buyer session",
        ["POST /api/v1/public/stores/{host}/buyer/account/delete"] = "Buyer account deletion; the handler validates the buyer session",
        ["GET /api/v1/public/stores/{host}/buyer/orders"] = "Buyer orders; the handler validates the buyer session",
        ["GET /api/v1/public/stores/{host}/buyer/orders/{orderId:guid}"] = "Buyer order detail; the handler validates the buyer session",
        ["POST /api/v1/public/stores/{host}/buyer/orders/{orderId:guid}/cancel"] = "Buyer order cancellation; the handler validates the buyer session",

        // src/Modules/Support/Modules.Support.Api/PublicSupportEndpoints.cs: el formulario público de soporte.
        ["GET /api/v1/public/support/{tenantSlug}/form"] = "Public support form definition",
        ["GET /api/v1/public/support/{tenantSlug}/geography/departments"] = "Public support form: departments",
        ["GET /api/v1/public/support/{tenantSlug}/geography/departments/{departmentId:guid}/cities"] = "Public support form: cities",
        ["POST /api/v1/public/support/{tenantSlug}/attachments"] = "Public support form: starts an anonymous attachment upload",
        ["POST /api/v1/public/support/{tenantSlug}/attachments/{fileId:guid}/complete"] = "Public support form: completes an anonymous attachment upload",
        ["POST /api/v1/public/support/{tenantSlug}/tickets"] = "Public support form: files a ticket",
        ["GET /api/v1/public/support/{tenantSlug}/consult"] = "Public support: ticket consultation page",
        ["POST /api/v1/public/support/{tenantSlug}/tickets/lookup"] = "Public support: ticket lookup by case number and PIN",
        ["POST /api/v1/public/support/{tenantSlug}/tickets/resend-pin"] = "Public support: resends the consultation PIN",
        ["POST /api/v1/public/support/{tenantSlug}/tickets/rating"] = "Public support: rates a closed ticket",
        ["POST /api/v1/public/support/{tenantSlug}/surveys/lookup"] = "Public support: survey lookup",
        ["POST /api/v1/public/support/{tenantSlug}/surveys/answer"] = "Public support: survey answer",
        ["POST /api/v1/public/projects/{tenantSlug}/quotation/lookup"] = "Public project quotation: reads it by its link; the handler validates the link",
        ["POST /api/v1/public/projects/{tenantSlug}/quotation/approve"] = "Public project quotation: the customer approves it by its link; the handler validates the link",
        ["POST /api/v1/public/projects/{tenantSlug}/quotation/request-changes"] = "Public project quotation: the customer asks for changes by its link; the handler validates the link",
        ["POST /api/v1/public/projects/{tenantSlug}/quotation/reject"] = "Public project quotation: the customer rejects it by its link; the handler validates the link",
        ["POST /api/v1/public/projects/{tenantSlug}/quotation/preview"] = "Public project quotation: previews the total of what the customer would approve; the handler validates the link",
        ["POST /api/v1/public/projects/{tenantSlug}/pre-invoice/lookup"] = "Public pre-invoice: reads it by its link; the handler validates the link",
        ["POST /api/v1/public/projects/{tenantSlug}/pre-invoice/accept"] = "Public pre-invoice: the customer accepts it by its link; the handler validates the link",
        ["POST /api/v1/public/projects/{tenantSlug}/pre-invoice/request-changes"] = "Public pre-invoice: the customer asks for changes by its link; the handler validates the link",
    };

    [Fact]
    public void EveryEndpointDeclaresItsAuthorization()
    {
        var undeclared = Endpoints()
            .Where(endpoint => !DeclaresAuthorization(endpoint))
            .SelectMany(Keys)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(
            undeclared.Count == 0,
            "Endpoints without authorization metadata (add RequireAuthorization(<policy>) or a deliberate AllowAnonymous and its "
            + $"row in {nameof(AllowList)}): {string.Join(", ", undeclared)}");
    }

    [Fact]
    public void AnonymousEndpointsAreExactlyTheAllowList()
    {
        var anonymous = Endpoints()
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .SelectMany(Keys)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        // Un anónimo sin fila falla, y una fila sin endpoint también.
        Assert.Equal(AllowList.Keys.Order(StringComparer.Ordinal), anonymous);
    }

    // Lo que ve quien llama: la política de respaldo también cubre un request que no casa con ningún endpoint. Sin ella, el
    // anónimo recibiría 404 y sabría qué rutas no existen; con ella, 401. Un llamador autenticado sigue viendo el 404.
    [Fact]
    public async Task AnAnonymousRequestToAnUnknownRouteIsUnauthorized()
    {
        var factory = host.Factory();
        var tenantId = Guid.CreateVersion7();
        var missingUrl = new Uri($"/api/v1/tenants/{tenantId}/no-existe", UriKind.Relative);
        using var anonymous = factory.CreateClient();
        using var authenticated = factory.CreateClient();
        // El stub de desarrollo exige las dos cabeceras de identidad.
        authenticated.DefaultRequestHeaders.Add("X-Subject-Id", "01900000-0000-7000-8000-000000000002");
        authenticated.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());

        using var anonymousResponse = await anonymous.PostAsJsonAsync(missingUrl, new { }, TestContext.Current.CancellationToken);
        using var authenticatedResponse = await authenticated.PostAsJsonAsync(missingUrl, new { }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, authenticatedResponse.StatusCode);
    }

    private IEnumerable<RouteEndpoint> Endpoints() =>
        host.Factory().Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    // La API externa usa RequireAuthorization(policy => ...): deja AuthorizationPolicy, no IAuthorizeData.
    private static bool DeclaresAuthorization(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
        || endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null
        || endpoint.Metadata.GetMetadata<AuthorizationPolicy>() is not null
        || endpoint.Metadata.GetMetadata<IAuthorizationRequirementData>() is not null;

    private static IEnumerable<string> Keys(RouteEndpoint endpoint)
    {
        var pattern = endpoint.RoutePattern.RawText ?? string.Empty;
        var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
        return methods is null || methods.Count == 0
            ? [$"* {pattern}"]
            : methods.Select(method => $"{method} {pattern}");
    }
}
