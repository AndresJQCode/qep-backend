using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Integrations.Api;
using Modules.Integrations.Application;
using Modules.Integrations.Application.Shopify;
using Modules.Integrations.Domain;
using Qep.Testing;
using static Modules.Integrations.IntegrationTests.IntegrationsApiHarness;

namespace Modules.Integrations.IntegrationTests;

/// <summary>La instalación de verdad por HTTP, hasta antes del enlace: inicio A, canje contra <see cref="FakeShopifyHandler"/>
/// y el <c>installId</c>. La comparten las pruebas del enlace, la de fugas y la del re-cifrado.</summary>
internal static class ShopifyFlow
{
    public const string Shop = "mi-tienda.myshopify.com";

    public const string SentinelAccessToken = "shpat_link-token-SENTINEL-6d5c";

    public const string SentinelRefreshToken = "shprt_link-refresh-SENTINEL-6d5c";

    public const string SentinelCode = "shopify-code-SENTINEL-link";

    private const string Timestamp = "1760796000";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string LinkUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/integrations/shopify/link";

    /// <summary>Los webhooks (sin ninguno previo) y el canje sano: el orden importa, ver
    /// <see cref="FakeShopifyHandler.ScriptWebhooks"/>.</summary>
    public static void ScriptHappyShop(
        FakeShopifyHandler shopify, string token = SentinelAccessToken, bool rejectWebhooks = false, string refreshToken = SentinelRefreshToken)
    {
        shopify.ScriptWebhooks(Shop, ShopifyWebhookCallbackUrl, rejectWebhooks);
        shopify.ScriptHappyInstall(Shop, token, refreshToken: refreshToken);
    }

    /// <summary>Inicio A con <paramref name="client"/> en <paramref name="tenantId"/> y canje anónimo; devuelve el installId.</summary>
    public static async Task<Guid> InstallAsync(WebApplicationFactory<Program> factory, HttpClient client, Guid tenantId)
    {
        var start = await SendAsync(
            client, HttpMethod.Post, $"/api/v1/tenants/{tenantId}/integrations/shopify/install/start",
            new { shop = Shop, redirectUri = ShopifyRedirectUri });
        start.EnsureSuccessStatusCode();
        var authorize = await start.Content.ReadFromJsonAsync<ShopifyAuthorizeResponse>(Ct);
        var state = Uri.UnescapeDataString(new Uri(authorize!.AuthorizeUrl).Query.TrimStart('?').Split('&')
            .Single(pair => pair.StartsWith("state=", StringComparison.Ordinal))[6..]);

        using var anonymous = factory.CreateUntrackedClient();
        var hmac = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(SentinelShopifyClientSecret),
            Encoding.UTF8.GetBytes($"code={SentinelCode}&shop={Shop}&state={state}&timestamp={Timestamp}")));
        var complete = await SendAsync(
            anonymous, HttpMethod.Post, IntegrationsEndpoints.ShopifyInstallCompleteRoute,
            new { code = SentinelCode, shop = Shop, state, hmac, timestamp = Timestamp, redirectUri = ShopifyRedirectUri });
        complete.EnsureSuccessStatusCode();
        return (await complete.Content.ReadFromJsonAsync<ShopifyInstallCompletedResponse>(Ct))!.InstallId;
    }
}

/// <summary>
/// Spec 2026-10-15 §4.3 paso 6 y §7 por HTTP: el enlace crea la conexión, la ruta y los webhooks contra
/// <see cref="FakeShopifyHandler"/>, borra la instalación y audita; revalida permiso, módulo y tenant (403); la misma
/// tienda en otro tenant es 422 <c>shop_already_linked</c> con el nombre de ese tenant.
/// </summary>
public sealed class ShopifyLinkApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<long> CountInstallsAsync(string connectionString) =>
        ScalarAsync<long>(connectionString, "SELECT count(*) FROM integrations.shopify_installs");

    [Fact]
    public async Task LinkCreatesConnectionRouteAndWebhooks()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var tenant = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId);

        var response = await SendAsync(owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId), new { installId });
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain("SENTINEL", text, StringComparison.Ordinal);
        var connection = await response.Content.ReadFromJsonAsync<ConnectionResponse>(Ct);
        Assert.NotNull(connection);
        Assert.Equal("shopify", connection.ProviderKey);
        Assert.Equal("Mi Tienda", connection.Name);
        Assert.Equal("Active", connection.Status);
        Assert.Equal($"/api/v1/tenants/{tenant.TenantId}/integrations/connections/{connection.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal(ShopifyFlow.Shop, connection.Fields["shopDomain"]);
        Assert.True(connection.Secrets["accessToken"].Readable);

        // La conexión, con los cinco ids; la ruta del webhook; la instalación ya no existe.
        Assert.Equal(
            "gid://shopify/WebhookSubscription/ORDERS_CREATE,gid://shopify/WebhookSubscription/ORDERS_UPDATED,"
            + "gid://shopify/WebhookSubscription/ORDERS_PAID,gid://shopify/WebhookSubscription/ORDERS_CANCELLED,"
            + "gid://shopify/WebhookSubscription/APP_UNINSTALLED",
            await ScalarAsync<string>(
                connectionString,
                "SELECT fields->>'webhookSubscriptionIds' FROM integrations.connections WHERE id = @id AND tenant_id = @tenantId AND status = 'Active'",
                ("id", connection.Id),
                ("tenantId", tenant.TenantId)));
        Assert.Equal(1, await ScalarAsync<long>(
            connectionString,
            """
            SELECT count(*) FROM integrations.connection_routes
            WHERE provider_key = 'shopify' AND external_id = @shop AND account_id IS NULL AND tenant_id = @tenantId AND connection_id = @id
            """,
            ("shop", ShopifyFlow.Shop),
            ("tenantId", tenant.TenantId),
            ("id", connection.Id)));
        Assert.Equal(0, await CountInstallsAsync(connectionString));
        Assert.Equal(1, await ScalarAsync<long>(
            connectionString,
            """
            SELECT count(*) FROM audit.entries
            WHERE source = 'integrations' AND action = 'integrations.connection.created' AND resource_id = @id
              AND changed_fields::text LIKE '%onboarding:shopify_oauth:A%'
            """,
            ("id", connection.Id.ToString())));

        // Las cinco altas, con el token canjeado, el enum de GraphQL, formato JSON y la URL configurada.
        var creates = factory.ShopifyHandler.Requests
            .Where(request => request.Body?.Contains("webhookSubscriptionCreate", StringComparison.Ordinal) == true)
            .ToArray();
        Assert.Equal(5, creates.Length);
        Assert.All(creates, request =>
        {
            Assert.Equal(ShopifyFlow.SentinelAccessToken, request.AccessToken);
            Assert.Contains($"\"uri\":\"{ShopifyWebhookCallbackUrl}\"", request.Body, StringComparison.Ordinal);
            Assert.Contains("\"format\":\"JSON\"", request.Body, StringComparison.Ordinal);
        });
        Assert.Contains(creates, request => request.Body!.Contains("\"topic\":\"APP_UNINSTALLED\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LinkOtherTenantSameShopReturns422()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var first = await RegisterTenantAsync(factory);
        var second = await RegisterTenantAsync(factory);
        await ExecuteAsync(
            connectionString, "UPDATE tenancy.tenants SET display_name = 'Distribuidora Andina' WHERE id = @id", ("id", first.TenantId));
        using var firstOwner = CreateClient(factory, first.OwnerUserId, first.TenantId, ManagePermissions);
        using var secondOwner = CreateClient(factory, second.OwnerUserId, second.TenantId, ManagePermissions);
        var firstInstall = await ShopifyFlow.InstallAsync(factory, firstOwner, first.TenantId);
        var linked = await SendAsync(firstOwner, HttpMethod.Post, ShopifyFlow.LinkUrl(first.TenantId), new { installId = firstInstall });
        Assert.Equal(HttpStatusCode.Created, linked.StatusCode);
        var secondInstall = await ShopifyFlow.InstallAsync(factory, secondOwner, second.TenantId);

        var response = await SendAsync(secondOwner, HttpMethod.Post, ShopifyFlow.LinkUrl(second.TenantId), new { installId = secondInstall });
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("integrations.shopify.shop_already_linked", (await ProblemAsync(response)).Code);
        Assert.Contains("Distribuidora Andina", text, StringComparison.Ordinal);
        Assert.DoesNotContain(first.TenantId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await CountConnectionsAsync(connectionString, second.TenantId));
        // La instalación del segundo sigue ahí: el error no la consume.
        Assert.Equal(1, await CountInstallsAsync(connectionString));
    }

    // GET /installs/{id} lo lee cualquiera con el id, así que el enlace revalida permiso, tenant, módulo y origen.
    [Fact]
    public async Task LinkRevalidatesPermissionTenantModuleAndOrigin()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var tenant = await RegisterTenantAsync(factory);
        var other = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        using var reader = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ReadPermissions);
        using var otherOwner = CreateClient(factory, other.OwnerUserId, other.TenantId, ManagePermissions);
        var installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId);
        var body = new { installId };

        var withoutPermission = await SendAsync(reader, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId), body);
        var crossTenantRoute = await SendAsync(owner, HttpMethod.Post, ShopifyFlow.LinkUrl(other.TenantId), body);
        // Iniciada desde el primer tenant: el dueño del otro tiene permiso en el suyo, pero la instalación no es suya.
        var mismatch = await SendAsync(otherOwner, HttpMethod.Post, ShopifyFlow.LinkUrl(other.TenantId), body);
        await SetModuleStatusAsync(connectionString, tenant.TenantId, "shopify", "inactive");
        var moduleOff = await SendAsync(owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId), body);
        var unknown = await SendAsync(otherOwner, HttpMethod.Post, ShopifyFlow.LinkUrl(other.TenantId), new { installId = Guid.NewGuid() });
        var missing = await SendAsync(otherOwner, HttpMethod.Post, ShopifyFlow.LinkUrl(other.TenantId), new { });

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, crossTenantRoute.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, mismatch.StatusCode);
        Assert.Equal("integrations.shopify.install_tenant_mismatch", (await ProblemAsync(mismatch)).Code);
        Assert.Equal(HttpStatusCode.Forbidden, moduleOff.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", (await ProblemAsync(moduleOff)).Code);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        var (missingCode, missingKeys) = await ProblemAsync(missing);
        Assert.Equal("validation.failed", missingCode);
        Assert.Equal(["installId"], missingKeys);
        Assert.Equal(1, await CountInstallsAsync(connectionString));
        Assert.Equal(0, await CountConnectionsAsync(connectionString, tenant.TenantId));
        Assert.Equal(0, await CountConnectionsAsync(connectionString, other.TenantId));
    }

    [Fact]
    public async Task LinkWebhooksRejectedCreatesTheConnectionNeedingAttention()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler, rejectWebhooks: true);
        var tenant = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId);

        var response = await SendAsync(owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId), new { installId });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var connection = await response.Content.ReadFromJsonAsync<ConnectionResponse>(Ct);
        Assert.Equal("NeedsAttention", connection!.Status);
        Assert.Equal("webhooks_not_registered", connection.LastFailureCode);
        Assert.Equal(0, await CountInstallsAsync(connectionString));
    }

    // Spec 2026-11-17 §2 y Review Focus 4: el enlace guarda el perfil de la tienda como campo interno; ni la respuesta del
    // enlace ni el GET de la conexión lo traen, ni el correo del comerciante.
    [Fact]
    public async Task TheShopProfileIsNotInTheConnectionResponse()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var tenant = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId);

        var link = await SendAsync(owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId), new { installId });
        var linkText = await link.Content.ReadAsStringAsync(Ct);
        var connection = System.Text.Json.JsonSerializer.Deserialize<ConnectionResponse>(
            linkText, System.Text.Json.JsonSerializerOptions.Web);
        var read = await owner.GetAsync($"/api/v1/tenants/{tenant.TenantId}/integrations/connections/{connection!.Id}", Ct);
        var readText = await read.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, link.StatusCode);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        foreach (var text in new[] { linkText, readText })
        {
            Assert.DoesNotContain(ShopifyFieldKeys.ShopProfile, text, StringComparison.Ordinal);
            Assert.DoesNotContain(FakeShopifyHandler.ProfileEmail, text, StringComparison.Ordinal);
            Assert.DoesNotContain("3001112233", text, StringComparison.Ordinal);
        }

        var stored = await ScalarAsync<string>(
            connectionString,
            "SELECT fields->>'shopProfile' FROM integrations.connections WHERE id = @id AND tenant_id = @tenantId",
            ("id", connection.Id),
            ("tenantId", tenant.TenantId));
        var profile = ShopifyShopProfile.TryParse(stored);
        Assert.NotNull(profile);
        Assert.Equal("COP", profile.CurrencyCode);
        Assert.Equal("Medellín", profile.BillingAddress?.City);
        Assert.Equal(0, await ScalarAsync<long>(
            connectionString,
            "SELECT count(*) FROM audit.entries WHERE changed_fields::text LIKE @email",
            ("email", $"%{FakeShopifyHandler.ProfileEmail}%")));
    }

    // Spec 2026-11-17 §3 y §7: al volver a instalar una tienda ya enlazada, la pantalla de enlace la ve en connectedShops
    // del tenant y ofrece «Ir a la configuración».
    [Fact]
    public async Task TheInstallShowsTheShopAlreadyInTheTenant()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var tenant = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var first = await SendAsync(
            owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId),
            new { installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId) });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var secondInstall = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId);
        var response = await owner.GetAsync($"/api/v1/integrations/shopify/installs/{secondInstall}", Ct);
        var install = await response.Content.ReadFromJsonAsync<ShopifyInstallResponse>(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = Assert.Single(install!.Tenants, candidate => candidate.TenantId == tenant.TenantId);
        Assert.True(row.CanLink);
        Assert.Equal([new ShopifyConnectedShopResponse("Mi Tienda", ShopifyFlow.Shop)], row.ConnectedShops);
    }

    // §4.1: desinstalar y volver a enlazar la misma tienda en el mismo tenant reutiliza la conexión, con el token nuevo.
    [Fact]
    public async Task LinkSameTenantTwiceReactivatesTheSameConnectionWithTheNewToken()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var tenant = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var first = await (await SendAsync(
                owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId),
                new { installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId) }))
            .Content.ReadFromJsonAsync<ConnectionResponse>(Ct);
        await ExecuteAsync(
            connectionString,
            "UPDATE integrations.connections SET status = 'NeedsAttention', last_failure_code = 'app_uninstalled' WHERE id = @id",
            ("id", first!.Id));
        factory.ShopifyHandler.Reset();
        // Ya están los cinco: el reenlace no crea ninguno.
        factory.ShopifyHandler.ScriptWebhooks(
            ShopifyFlow.Shop, ShopifyWebhookCallbackUrl, false, "ORDERS_CREATE", "ORDERS_UPDATED", "ORDERS_PAID", "ORDERS_CANCELLED", "APP_UNINSTALLED");
        factory.ShopifyHandler.ScriptHappyInstall(ShopifyFlow.Shop, "shpat_second-token-SENTINEL");
        var secondInstall = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId);
        var createsBefore = factory.ShopifyHandler.Requests.Count(request => request.Body?.Contains("webhookSubscriptionCreate", StringComparison.Ordinal) == true);

        var response = await SendAsync(owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId), new { installId = secondInstall, name = "Tienda principal" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var relinked = await response.Content.ReadFromJsonAsync<ConnectionResponse>(Ct);
        Assert.Equal(first.Id, relinked!.Id);
        Assert.Equal("Active", relinked.Status);
        Assert.Equal("Tienda principal", relinked.Name);
        Assert.Equal(1, await CountConnectionsAsync(connectionString, tenant.TenantId));
        Assert.Equal(createsBefore, factory.ShopifyHandler.Requests.Count(request => request.Body?.Contains("webhookSubscriptionCreate", StringComparison.Ordinal) == true));
        Assert.Equal(
            "shpat_second-token-SENTINEL",
            factory.ShopifyHandler.Requests.Last(request => request.Body?.Contains("webhookSubscriptions(first", StringComparison.Ordinal) == true).AccessToken);
        Assert.Equal(1, await ScalarAsync<long>(
            connectionString,
            "SELECT count(*) FROM integrations.connections WHERE id = @id AND status = 'Active'",
            ("id", first.Id)));
    }

    // Por HTTP: una tienda pausada cuyo resume no logra registrar los webhooks responde
    // integrations.shopify.webhooks_not_registered, no credentials_rejected con el token marcado.
    [Fact]
    public async Task ResumeWithWebhooksRejectedAnswersWebhooksNotRegistered()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var tenant = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var linked = await (await SendAsync(
                owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId),
                new { installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId) }))
            .Content.ReadFromJsonAsync<ConnectionResponse>(Ct);
        var url = ConnectionUrl(tenant.TenantId, linked!.Id);
        (await SendAsync(owner, HttpMethod.Post, $"{url}/pause", ifMatch: $"\"{linked.Version}\"")).EnsureSuccessStatusCode();
        factory.ShopifyHandler.Reset();
        factory.ShopifyHandler.ScriptWebhooks(ShopifyFlow.Shop, ShopifyWebhookCallbackUrl, rejectCreate: true);
        factory.ShopifyHandler.ScriptHappyInstall(ShopifyFlow.Shop, ShopifyFlow.SentinelAccessToken);

        var resumed = await SendAsync(owner, HttpMethod.Post, $"{url}/resume", ifMatch: $"\"{linked.Version + 1}\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, resumed.StatusCode);
        var (code, keys) = await ProblemAsync(resumed);
        Assert.Equal("integrations.shopify.webhooks_not_registered", code);
        Assert.Empty(keys);
        Assert.Equal(1, await ScalarAsync<long>(
            connectionString,
            "SELECT count(*) FROM integrations.connections WHERE id = @id AND status = 'NeedsAttention' AND last_failure_code = 'webhooks_not_registered'",
            ("id", linked.Id)));
    }

    // Spec 2026-11-12 §6.1: la instalación vive 7 días y su token, 1 hora. Enlazar una cuyo token está por vencer lo
    // refresca primero, antes de registrar webhooks, y la conexión guarda el par refrescado con sus vencimientos.
    [Fact]
    public async Task LinkAnInstallWhoseTokenIsAboutToExpireRefreshesItFirst()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ScriptRefresh(factory.ShopifyHandler, HttpStatusCode.OK);
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var tenant = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId);
        await ExecuteAsync(
            connectionString,
            "UPDATE integrations.shopify_installs SET access_token_expires_at = now() + interval '5 minutes' WHERE id = @id",
            ("id", installId));
        var afterExchange = factory.ShopifyHandler.Requests.Count;

        var response = await SendAsync(owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId), new { installId });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain("SENTINEL", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var connection = await response.Content.ReadFromJsonAsync<ConnectionResponse>(Ct);
        var linkRequests = factory.ShopifyHandler.Requests.Skip(afterExchange).ToArray();
        var refresh = Array.FindIndex(linkRequests, request => request.Body?.Contains("grant_type=refresh_token", StringComparison.Ordinal) == true);
        var firstCreate = Array.FindIndex(
            linkRequests, request => request.Body?.Contains("webhookSubscriptionCreate", StringComparison.Ordinal) == true);
        Assert.Equal(0, refresh);
        Assert.True(firstCreate > refresh);
        Assert.Contains($"refresh_token={ShopifyFlow.SentinelRefreshToken}", linkRequests[refresh].Body, StringComparison.Ordinal);
        Assert.All(
            linkRequests.Where(request => request.Body?.Contains("webhookSubscription", StringComparison.Ordinal) == true),
            request => Assert.Equal(RefreshedAccessToken, request.AccessToken));
        Assert.Equal(RefreshedAccessToken, await StoredSecretAsync(factory, tenant.TenantId, connection!.Id, ShopifyFieldKeys.AccessToken));
        Assert.Equal(RefreshedRefreshToken, await StoredSecretAsync(factory, tenant.TenantId, connection.Id, ShopifyFieldKeys.RefreshToken));
        Assert.NotNull(await ScalarAsync<string>(
            connectionString,
            "SELECT fields->>'tokenExpiresAt' FROM integrations.connections WHERE id = @id AND fields ? 'refreshTokenExpiresAt'",
            ("id", connection.Id)));
        Assert.Equal(0, await CountInstallsAsync(connectionString));
    }

    // Si el refresh token de la instalación ya no sirve, el enlace falla sin crear una conexión que se caería en una hora.
    [Fact]
    public async Task LinkWhenTheInstallRefreshAnswers401FailsWithoutAConnection()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        ScriptRefresh(factory.ShopifyHandler, HttpStatusCode.Unauthorized);
        ShopifyFlow.ScriptHappyShop(factory.ShopifyHandler);
        var tenant = await RegisterTenantAsync(factory);
        using var owner = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        var installId = await ShopifyFlow.InstallAsync(factory, owner, tenant.TenantId);
        await ExecuteAsync(
            connectionString,
            "UPDATE integrations.shopify_installs SET access_token_expires_at = now() + interval '5 minutes' WHERE id = @id",
            ("id", installId));

        var response = await SendAsync(owner, HttpMethod.Post, ShopifyFlow.LinkUrl(tenant.TenantId), new { installId });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("integrations.shopify.install_expired", (await ProblemAsync(response)).Code);
        Assert.DoesNotContain("SENTINEL", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", await RequestFailuresTextAsync(connectionString), StringComparison.Ordinal);
        Assert.Equal(0, await CountConnectionsAsync(connectionString, tenant.TenantId));
        Assert.Equal(1, await CountInstallsAsync(connectionString));
        Assert.DoesNotContain(
            factory.ShopifyHandler.Requests, request => request.Body?.Contains("webhookSubscription", StringComparison.Ordinal) == true);
    }

    private const string RefreshedAccessToken = "shpat_refreshed-link-SENTINEL";

    private const string RefreshedRefreshToken = "shprt_refreshed-link-SENTINEL";

    /// <summary>El refresco de la tienda; un 401 repite el refresh token en el cuerpo, para probar que no se filtra.</summary>
    private static void ScriptRefresh(FakeShopifyHandler shopify, HttpStatusCode status) =>
        shopify.ScriptRefresh(ShopifyFlow.Shop, RefreshedAccessToken, RefreshedRefreshToken, status);

    private static async Task<string> StoredSecretAsync(QepApiFactory factory, Guid tenantId, Guid connectionId, string fieldKey)
    {
        using var scope = factory.Services.CreateScope();
        var connection = await scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().FindAsync(tenantId, connectionId, Ct);
        var secret = Assert.Single(connection!.Secrets, stored => stored.FieldKey == fieldKey);
        Assert.True(scope.ServiceProvider.GetRequiredService<ISecretProtector>()
            .TryUnprotect(connectionId, fieldKey, secret.Protected, out var plaintext));
        return plaintext;
    }

    // Dos enlaces de la misma tienda que pasan la lectura de la ruta a la vez. Si el ganador es del mismo
    // tenant (doble clic), el perdedor no puede leer «otro tenant»: es concurrency.conflict, choque por la ruta o por el
    // nombre. Si es de otro tenant, shop_already_linked.
    [Theory]
    [InlineData(true, "Mi Tienda", "concurrency.conflict")]
    [InlineData(true, "Otro nombre", "concurrency.conflict")]
    [InlineData(false, "Mi Tienda", "integrations.shopify.shop_already_linked")]
    public async Task LinkRaceOnTheSameShopIsTranslatedByWhoWon(bool sameTenant, string loserName, string expectedCode)
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        var loserTenant = sameTenant ? tenantId : Guid.CreateVersion7();

        using var winnerScope = factory.Services.CreateScope();
        using var loserScope = factory.Services.CreateScope();
        Stage(winnerScope.ServiceProvider, tenantId, "Mi Tienda");
        Stage(loserScope.ServiceProvider, loserTenant, loserName);
        await winnerScope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);

        var error = await Record.ExceptionAsync(() =>
            loserScope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct));

        var code = error switch
        {
            BuildingBlocks.Application.RequestConcurrencyException concurrency => concurrency.Code,
            BuildingBlocks.Domain.DomainException domain => domain.Code,
            _ => error?.GetType().Name,
        };
        Assert.Equal(expectedCode, code);
        if (sameTenant)
        {
            Assert.DoesNotContain("another tenant", error!.Message, StringComparison.Ordinal);
        }
    }

    private static void Stage(IServiceProvider services, Guid tenantId, string name)
    {
        var protector = services.GetRequiredService<ISecretProtector>();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Shopify, tenantId, name,
            new Dictionary<string, string> { [ShopifyFieldKeys.ShopDomain] = ShopifyFlow.Shop },
            new Dictionary<string, string> { [ShopifyFieldKeys.AccessToken] = "shpat_race" },
            protector.Protect, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        services.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        services.GetRequiredService<IConnectionRouteRepository>().Add(
            IntegrationConnectionRoute.Create(IntegrationProviders.Shopify.Key, ShopifyFlow.Shop, null, tenantId, connection.Id));
    }
}
