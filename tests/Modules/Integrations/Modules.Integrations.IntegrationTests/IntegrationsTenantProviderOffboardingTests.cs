using System.Net;
using System.Text.RegularExpressions;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Integrations.Application;
using Modules.Integrations.Application.Shopify;
using Modules.Integrations.Domain;
using Modules.Integrations.Infrastructure.Offboarding;
using static Modules.Integrations.IntegrationTests.IntegrationsApiHarness;

namespace Modules.Integrations.IntegrationTests;

/// <summary>
/// Spec 2026-12-10 §2.5 y §2.6: al eliminar una empresa, Integrations da de baja ante Meta cada WABA y cada cuenta de Instagram, y
/// ante Shopify cada tienda, con el token de su conexión. Una cuenta o tienda que otra empresa también usa no se toca, un fallo del
/// proveedor vuelve como Failed con un código fijo sin lanzar, y ningún token llega a los logs ni al resultado. Todo contra los dobles
/// HTTP del host: ninguna prueba sale a Meta ni a Shopify.
/// </summary>
public sealed class IntegrationsTenantProviderOffboardingTests
{
    private const string WabaToken = "meta-access-token-SENTINEL-waba222";
    private const string OtherWabaToken = "meta-access-token-SENTINEL-waba224";
    private const string InstagramToken = "ig-access-token-SENTINEL-9001";
    private const string ShopifyToken = "shpat_offboarding-token-SENTINEL";
    private const string Store = "tienda-a.myshopify.com";

    /// <summary>Sella con una llave que el host no tiene: <see cref="ISecretProtector.TryUnprotect"/> devuelve false.</summary>
    private static readonly SecretSealer SealWithRetiredKey = (_, _, _) => new ProtectedSecret("retired-key", [1, 2, 3]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string GraphQl(string shop) => $"^{Regex.Escape(shop)}/admin/api/[0-9-]+/graphql\\.json$";

    private static void ScriptUninstall(FakeShopifyHandler shopify, string shop) =>
        shopify.RespondWhen(GraphQl(shop), "appUninstall", _ => FakeShopifyHandler.Json(
            HttpStatusCode.OK, """{"data":{"appUninstall":{"app":{"id":"gid://shopify/App/1"},"userErrors":[]}}}"""));

    // Criterio 1.
    [Fact]
    public async Task EachWabaInstagramAccountAndStoreOfTheTenantIsCalledOnce()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Ventas", "111", "222", WabaToken);
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Soporte", "113", "222", WabaToken);
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Bodega", "115", "224", OtherWabaToken);
        await SeedInstagramConnectionAsync(factory, tenantId, "9001", InstagramToken);
        await SeedShopifyConnectionAsync(factory, tenantId, Store, ShopifyToken);
        await SeedSiigoConnectionAsync(factory, tenantId);
        ScriptUninstall(factory.ShopifyHandler, Store);

        var results = await OffboardAsync(factory, tenantId);

        Assert.Equal(
            [
                new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.Done, null),
                new ProviderOffboardingResult("whatsapp-cloud", "224", ProviderOffboardingOutcome.Done, null),
                new ProviderOffboardingResult("instagram", "9001", ProviderOffboardingOutcome.Done, null),
                new ProviderOffboardingResult("shopify", Store, ProviderOffboardingOutcome.Done, null),
            ],
            results);
        Assert.Equal(
            [
                ("DELETE", "/v24.0/222/subscribed_apps", $"Bearer {WabaToken}"),
                ("DELETE", "/v24.0/224/subscribed_apps", $"Bearer {OtherWabaToken}"),
            ],
            factory.MetaHandler.Requests.Select(request => (request.Method.Method, request.Uri!.AbsolutePath, request.Authorization)).ToArray());
        var instagram = Assert.Single(factory.InstagramHandler.Requests);
        Assert.Equal(
            ("DELETE", "/v24.0/9001/subscribed_apps", $"Bearer {InstagramToken}"),
            (instagram.Method.Method, instagram.Uri!.AbsolutePath, instagram.Authorization));
        var shopify = Assert.Single(factory.ShopifyHandler.Requests);
        Assert.Equal((Store, ShopifyToken), (shopify.Uri!.Host, shopify.AccessToken));
        Assert.Contains("appUninstall", shopify.Body, StringComparison.Ordinal);
    }

    // Criterio 2.
    [Fact]
    public async Task AProviderThatFailsComesBackAsFailedWithItsReason()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Ventas", "111", "222", WabaToken);
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Bodega", "115", "224", OtherWabaToken);
        await SeedInstagramConnectionAsync(factory, tenantId, "9001", InstagramToken);
        await SeedShopifyConnectionAsync(factory, tenantId, Store, ShopifyToken);
        factory.MetaHandler.Respond("/222/subscribed_apps", HttpStatusCode.InternalServerError, "{}");
        factory.ShopifyHandler.Respond(GraphQl(Store), HttpStatusCode.Unauthorized, """{"errors":"Invalid API key or access token"}""");

        var results = await OffboardAsync(factory, tenantId);

        Assert.Equal(
            [
                new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.Failed, "http_500"),
                new ProviderOffboardingResult("whatsapp-cloud", "224", ProviderOffboardingOutcome.Done, null),
                new ProviderOffboardingResult("instagram", "9001", ProviderOffboardingOutcome.Done, null),
                new ProviderOffboardingResult("shopify", Store, ProviderOffboardingOutcome.Failed, "http_401"),
            ],
            results);
    }

    // Criterio 3: una WABA tiene varios números, y otra empresa puede tener uno de ellos.
    [Fact]
    public async Task AWabaThatAnotherTenantAlsoUsesIsNotUnsubscribed()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Ventas", "111", "222", WabaToken);
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Bodega", "115", "224", OtherWabaToken);
        await SeedWhatsAppConnectionAsync(factory, Guid.CreateVersion7(), "Testigo", "333", "222");

        var results = await OffboardAsync(factory, tenantId);

        Assert.Equal(
            [
                new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.KeptShared, null),
                new ProviderOffboardingResult("whatsapp-cloud", "224", ProviderOffboardingOutcome.Done, null),
            ],
            results);
        Assert.Equal(
            ["/v24.0/224/subscribed_apps"],
            factory.MetaHandler.Requests.Select(request => request.Uri!.AbsolutePath).ToArray());
    }

    // Criterio 3: appUninstall le quitaría la app a la empresa que está enlazando la tienda.
    [Fact]
    public async Task AStoreThatAnotherTenantIsLinkingIsNotUninstalled()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        const string expiredStore = "tienda-b.myshopify.com";
        await SeedShopifyConnectionAsync(factory, tenantId, Store, ShopifyToken);
        await SeedShopifyConnectionAsync(factory, tenantId, expiredStore, ShopifyToken);
        await SeedInstallAsync(factory, Store, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        await SeedInstallAsync(factory, expiredStore, Guid.CreateVersion7(), DateTimeOffset.UtcNow.AddDays(-8));
        ScriptUninstall(factory.ShopifyHandler, expiredStore);

        var results = await OffboardAsync(factory, tenantId);

        Assert.Equal(
            [
                new ProviderOffboardingResult("shopify", Store, ProviderOffboardingOutcome.KeptShared, null),
                new ProviderOffboardingResult("shopify", expiredStore, ProviderOffboardingOutcome.Done, null),
            ],
            results.OrderBy(result => result.Account, StringComparer.Ordinal));
        Assert.Equal([expiredStore], factory.ShopifyHandler.Requests.Select(request => request.Uri!.Host).ToArray());
    }

    [Fact]
    public async Task AnExpiredShopifyTokenOrAnUninstalledAppIsNotCalled()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        const string uninstalledStore = "tienda-b.myshopify.com";
        await SeedShopifyConnectionAsync(factory, tenantId, Store, ShopifyToken, tokenExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        await SeedShopifyConnectionAsync(factory, tenantId, uninstalledStore, ShopifyToken, appUninstalled: true);

        var results = await OffboardAsync(factory, tenantId);

        Assert.Equal(
            [
                new ProviderOffboardingResult("shopify", Store, ProviderOffboardingOutcome.Failed, "token_expired"),
                new ProviderOffboardingResult("shopify", uninstalledStore, ProviderOffboardingOutcome.AlreadyGone, null),
            ],
            results.OrderBy(result => result.Account, StringComparer.Ordinal));
        Assert.Empty(factory.ShopifyHandler.Requests);
    }

    // Instagram no se refresca acá (lo hace InstagramTokenRefreshWorker): un token vencido no se manda.
    [Fact]
    public async Task AnExpiredInstagramTokenIsNotCalled()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedInstagramConnectionAsync(factory, tenantId, "9001", InstagramToken, tokenExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-5));

        var results = await OffboardAsync(factory, tenantId);

        Assert.Equal(
            [new ProviderOffboardingResult("instagram", "9001", ProviderOffboardingOutcome.Failed, "token_expired")],
            results);
        Assert.Empty(factory.InstagramHandler.Requests);
    }

    // Un secreto sellado con una llave que el host ya no tiene no se deja descifrar: no hay con qué llamar.
    [Fact]
    public async Task ASecretThatCannotBeDecryptedIsRecordedAsNoTokenWithoutCalling()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedUndecryptableWhatsAppConnectionAsync(factory, tenantId, "Ventas", "111", "222", WabaToken);
        await SeedInstagramConnectionAsync(factory, tenantId, "9001", InstagramToken, undecryptable: true);

        var results = await OffboardAsync(factory, tenantId);

        Assert.Equal(
            [
                new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.Failed, "no_token"),
                new ProviderOffboardingResult("instagram", "9001", ProviderOffboardingOutcome.Failed, "no_token"),
            ],
            results);
        Assert.Empty(factory.MetaHandler.Requests);
        Assert.Empty(factory.InstagramHandler.Requests);
    }

    // Lo que lanza la llamada al proveedor (aquí, un bug del cliente HTTP) queda unexpected_error y la baja sigue con las demás.
    [Fact]
    public async Task AnUnexpectedErrorOfACallIsRecordedAndTheOtherAccountsAreStillCalled()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Ventas", "111", "222", WabaToken);
        await SeedInstagramConnectionAsync(factory, tenantId, "9001", InstagramToken);
        await SeedShopifyConnectionAsync(factory, tenantId, Store, ShopifyToken);
        ScriptUninstall(factory.ShopifyHandler, Store);
        factory.MetaHandler.Throw = new InvalidOperationException("boom");

        var results = await OffboardAsync(factory, tenantId);

        Assert.Equal(
            [
                new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.Failed, "unexpected_error"),
                new ProviderOffboardingResult("instagram", "9001", ProviderOffboardingOutcome.Done, null),
                new ProviderOffboardingResult("shopify", Store, ProviderOffboardingOutcome.Done, null),
            ],
            results);
        Assert.Single(factory.InstagramHandler.Requests);
        Assert.Single(factory.ShopifyHandler.Requests);
    }

    // El apagado del host no es el presupuesto: la cancelación sube y la cuenta no se anota budget_exhausted.
    [Fact]
    public async Task TheHostShutdownCancelsTheOffboardingInsteadOfRecordingBudgetExhausted()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Ventas", "111", "222", WabaToken);
        using var host = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        // El host se apaga mientras Meta responde; el cuerpo tarda más que la prueba.
        factory.MetaHandler.RespondWith("/subscribed_apps", _ =>
        {
            host.Cancel();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new SlowContent(TimeSpan.FromSeconds(30)) };
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OffboardAsync(factory, tenantId, cancellationToken: host.Token));

        Assert.Single(factory.MetaHandler.Requests);
    }

    [Fact]
    public async Task TheCallsStopWhenTheBudgetRunsOut()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedWhatsAppConnectionAsync(factory, tenantId, "Ventas", "111", "222", WabaToken);
        await SeedInstagramConnectionAsync(factory, tenantId, "9001", InstagramToken);
        await SeedShopifyConnectionAsync(factory, tenantId, Store, ShopifyToken);
        // Meta tarda más que el presupuesto; el cliente lo deja de esperar cuando el presupuesto se agota.
        factory.MetaHandler.RespondWith("/subscribed_apps", _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new SlowContent(TimeSpan.FromSeconds(30)),
        });

        var results = await OffboardAsync(factory, tenantId, TimeSpan.FromSeconds(1));

        Assert.Equal(
            [
                new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.Failed, "budget_exhausted"),
                new ProviderOffboardingResult("instagram", "9001", ProviderOffboardingOutcome.Failed, "budget_exhausted"),
                new ProviderOffboardingResult("shopify", Store, ProviderOffboardingOutcome.Failed, "budget_exhausted"),
            ],
            results);
        Assert.Empty(factory.InstagramHandler.Requests);
        Assert.Empty(factory.ShopifyHandler.Requests);
    }

    // Host propio, fuera del pool: la captura de logs deriva el host.
    [Fact]
    public async Task NoTokenReachesTheLogsOrTheResult()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), hostedServices: false);
        var logs = new CapturedLogs();
        using var host = factory.WithCapturedLogs(logs);
        var tenantId = Guid.CreateVersion7();
        await SeedWhatsAppConnectionAsync(host, tenantId, "Ventas", "111", "222");
        await SeedWhatsAppConnectionAsync(host, tenantId, "Bodega", "115", "224");
        await SeedShopifyConnectionAsync(host, tenantId, Store, ShopifyToken);
        // Meta y Shopify repiten el token en el error.
        factory.MetaHandler.Respond(
            "/222/subscribed_apps", HttpStatusCode.BadRequest,
            $$$"""{"error":{"message":"Invalid token {{{SentinelMetaAccessToken}}}","type":"OAuthException","code":190,"fbtrace_id":"trace"}}""");
        factory.ShopifyHandler.Respond(GraphQl(Store), HttpStatusCode.Unauthorized, $$"""{"errors":"bad token {{ShopifyToken}}"}""");

        var results = await OffboardAsync(host, tenantId);

        Assert.Equal(
            [
                new ProviderOffboardingResult("whatsapp-cloud", "222", ProviderOffboardingOutcome.Failed, "graph_190"),
                new ProviderOffboardingResult("whatsapp-cloud", "224", ProviderOffboardingOutcome.Done, null),
                new ProviderOffboardingResult("shopify", Store, ProviderOffboardingOutcome.Failed, "http_401"),
            ],
            results);
        // Control positivo: la baja sí registra cada cuenta.
        Assert.Contains("Provider offboarding of tenant", logs.AllText, StringComparison.Ordinal);
        var resultText = string.Join('\n', results.Select(result => result.ToString()));
        foreach (var token in new[] { SentinelMetaAccessToken, ShopifyToken })
        {
            Assert.DoesNotContain(token, logs.AllText, StringComparison.Ordinal);
            Assert.DoesNotContain(token, resultText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ATenantWithoutMetaOrShopifyConnectionsCallsNobody()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        var tenantId = Guid.CreateVersion7();
        await SeedSiigoConnectionAsync(factory, tenantId);

        var results = await OffboardAsync(factory, tenantId);

        Assert.Empty(results);
        Assert.Empty(factory.MetaHandler.Requests);
        Assert.Empty(factory.InstagramHandler.Requests);
        Assert.Empty(factory.ShopifyHandler.Requests);
    }

    private static async Task<IReadOnlyList<ProviderOffboardingResult>> OffboardAsync(
        WebApplicationFactory<Program> host, Guid tenantId, TimeSpan? budget = null, CancellationToken? cancellationToken = null)
    {
        using var scope = host.Services.CreateScope();
        var offboarding = scope.ServiceProvider.GetServices<ITenantProviderOffboarding>().Single(value => value.Source == "integrations");
        if (budget is { } limit)
        {
            ((IntegrationsTenantProviderOffboarding)offboarding).Budget = limit;
        }

        return await offboarding.OffboardAsync(tenantId, cancellationToken ?? Ct);
    }

    /// <summary>Una conexión whatsapp-cloud con su ruta, como <c>IntegrationsApiHarness.SeedWhatsAppConnectionAsync</c>, pero con el
    /// token sellado con una llave que el host no tiene.</summary>
    private static async Task SeedUndecryptableWhatsAppConnectionAsync(
        WebApplicationFactory<Program> host, Guid tenantId, string name, string phoneNumberId, string wabaId, string accessToken)
    {
        using var scope = host.Services.CreateScope();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.WhatsAppCloud,
            tenantId,
            name,
            new Dictionary<string, string>
            {
                [WhatsAppCloudFieldKeys.DisplayPhoneNumber] = "+57 300 123 4567",
                [WhatsAppCloudFieldKeys.VerifiedName] = "Prueba",
                [WhatsAppCloudFieldKeys.PhoneNumberId] = phoneNumberId,
                [WhatsAppCloudFieldKeys.WabaId] = wabaId,
                [WhatsAppCloudFieldKeys.QualityRating] = "GREEN",
            },
            new Dictionary<string, string> { [WhatsAppCloudFieldKeys.AccessToken] = accessToken },
            SealWithRetiredKey,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        scope.ServiceProvider.GetRequiredService<IConnectionRouteRepository>().Add(
            IntegrationConnectionRoute.Create(IntegrationProviders.WhatsAppCloud.Key, phoneNumberId, wabaId, tenantId, connection.Id));
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>Una conexión de Instagram con su ruta, por el repositorio del host (como <c>SeedWhatsAppConnectionAsync</c>). Por
    /// defecto el token vence en 50 días; con <paramref name="undecryptable"/> queda sellado con una llave que el host no tiene.</summary>
    private static async Task SeedInstagramConnectionAsync(
        WebApplicationFactory<Program> host, Guid tenantId, string igUserId, string token, DateTimeOffset? tokenExpiresAt = null,
        bool undecryptable = false)
    {
        using var scope = host.Services.CreateScope();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Instagram,
            tenantId,
            "Instagram",
            new Dictionary<string, string>
            {
                [InstagramFieldKeys.IgUserId] = igUserId,
                [InstagramFieldKeys.Username] = "origenbotanico",
                [InstagramFieldKeys.TokenExpiresAt] = ShopifyTokenRefresh.Format(tokenExpiresAt ?? DateTimeOffset.UtcNow.AddDays(50)),
            },
            new Dictionary<string, string> { [InstagramFieldKeys.AccessToken] = token },
            undecryptable ? SealWithRetiredKey : new SecretSealer(protector.Protect),
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        scope.ServiceProvider.GetRequiredService<IConnectionRouteRepository>().Add(
            IntegrationConnectionRoute.Create(IntegrationProviders.Instagram.Key, igUserId, null, tenantId, connection.Id));
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>Una tienda enlazada con su ruta, por el repositorio del host. Por defecto el token vence en una hora.</summary>
    private static async Task SeedShopifyConnectionAsync(
        WebApplicationFactory<Program> host, Guid tenantId, string shop, string token, DateTimeOffset? tokenExpiresAt = null,
        bool appUninstalled = false)
    {
        using var scope = host.Services.CreateScope();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var now = DateTimeOffset.UtcNow;
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Shopify,
            tenantId,
            shop,
            new Dictionary<string, string>
            {
                [ShopifyFieldKeys.ShopDomain] = shop,
                [ShopifyFieldKeys.ShopName] = "Mi Tienda",
                [ShopifyFieldKeys.TokenExpiresAt] = ShopifyTokenRefresh.Format(tokenExpiresAt ?? now.AddHours(1)),
            },
            new Dictionary<string, string>
            {
                [ShopifyFieldKeys.AccessToken] = token,
                [ShopifyFieldKeys.RefreshToken] = "shprt_offboarding-refresh-SENTINEL",
            },
            protector.Protect,
            Guid.CreateVersion7(),
            now);
        if (appUninstalled)
        {
            connection.MarkNeedsAttention(ConnectionFailureCodes.AppUninstalled, now);
        }

        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        scope.ServiceProvider.GetRequiredService<IConnectionRouteRepository>().Add(
            IntegrationConnectionRoute.Create(IntegrationProviders.Shopify.Key, shop, null, tenantId, connection.Id));
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
    }

    private static async Task SeedSiigoConnectionAsync(WebApplicationFactory<Program> host, Guid tenantId)
    {
        using var scope = host.Services.CreateScope();
        var connection = IntegrationConnection.Create(
            IntegrationProviders.Siigo,
            tenantId,
            "Siigo principal",
            new Dictionary<string, string> { [SiigoFieldKeys.Username] = "api@siigo-test.example.co" },
            new Dictionary<string, string> { [SiigoFieldKeys.AccessKey] = "siigo-access-key-sentinel" },
            scope.ServiceProvider.GetRequiredService<ISecretProtector>().Protect,
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>Una instalación ya canjeada e iniciada por otra empresa (como <c>IntegrationsTenantDataPurgerTests</c>). Canjeada en
    /// <paramref name="exchangedAt"/>: vive 7 días desde ahí.</summary>
    private static async Task SeedInstallAsync(WebApplicationFactory<Program> host, string shopDomain, Guid tenantId, DateTimeOffset exchangedAt)
    {
        var install = ShopifyInstall.Start(
            Guid.CreateVersion7(), shopDomain, Convert.ToBase64String(Guid.NewGuid().ToByteArray()).TrimEnd('='),
            "https://qep.qcode.co/shopify/callback", tenantId, Guid.CreateVersion7(), exchangedAt);
        install.MarkExchanged(
            "12345678", "Mi Tienda", "read_orders", new ProtectedSecret("test", [1]), new ProtectedSecret("test", [2]),
            exchangedAt.AddHours(1), exchangedAt.AddDays(90), exchangedAt);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IShopifyInstallRepository>().Add(install);
        await scope.ServiceProvider.GetRequiredService<IIntegrationsUnitOfWork>().SaveChangesAsync(Ct);
    }

    /// <summary>Un cuerpo que tarda en llegar y deja de esperar si cancelan: el cliente lo lee con el token del presupuesto.</summary>
    private sealed class SlowContent(TimeSpan delay) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            await stream.WriteAsync("{}"u8.ToArray(), cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }
}
