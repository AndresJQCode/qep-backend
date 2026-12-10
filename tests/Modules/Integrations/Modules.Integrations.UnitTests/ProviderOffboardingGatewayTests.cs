using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Integrations.Application;
using Modules.Integrations.Application.Shopify;
using Modules.Integrations.Infrastructure;
using Modules.Integrations.Infrastructure.Meta;
using Modules.Integrations.Infrastructure.Shopify;

namespace Modules.Integrations.UnitTests;

/// <summary>Spec 2026-12-10 §2.2: las tres llamadas de baja ante el proveedor al eliminar una empresa. La WABA y la cuenta de
/// Instagram se sueltan con <c>DELETE /{id}/subscribed_apps</c> y el token en Bearer; la app de Shopify, con la mutation
/// <c>appUninstall</c> y el token en <c>X-Shopify-Access-Token</c>. Ningún token viaja en la URL ni llega a un log.</summary>
public sealed class ProviderOffboardingGatewayTests : IDisposable
{
    private const string MetaToken = "meta-access-token-SENTINEL-off1";
    private const string InstagramToken = "ig-access-token-SENTINEL-off2";
    private const string ShopifyToken = "shpat_token-SENTINEL-off3";
    private const string Shop = "tienda-a.myshopify.com";

    private readonly StubGraphHandler _meta = new();
    private readonly StubGraphHandler _instagram = new();
    private readonly StubShopifyHandler _shopify = new();
    private readonly UnitTestLogs _logs = new();
    private readonly ServiceProvider _services;

    public ProviderOffboardingGatewayTests()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:QepDatabase"] = "Host=localhost;Database=unit;Username=x;Password=x",
                ["Meta:App:AppId"] = "123",
                ["Meta:App:ConfigId"] = "456",
                ["Meta:App:GraphApiVersion"] = "v24.0",
                ["Meta:App:AppSecret"] = "meta-app-secret-SENTINEL-off",
                ["Meta:Instagram:GraphApiVersion"] = "v24.0",
                ["Shopify:App:ClientId"] = "shopify-client-id-off",
                ["Shopify:App:ClientSecret"] = "shopify-client-secret-SENTINEL-off",
                ["Shopify:App:ApiVersion"] = "2026-10",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(_logs));
        services.AddSingleton<IHostEnvironment>(new UnitTestHostEnvironment());
        services.AddIntegrationsInfrastructure(configuration);
        services.AddHttpClient(MetaGraphClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _meta);
        services.AddHttpClient(InstagramGraphClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _instagram);
        services.AddHttpClient(ShopifyAdminGateway.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _shopify);
        _services = services.BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheWabaUnsubscribeIsADeleteWithTheTokenInTheHeader()
    {
        _meta.Body = """{"success":true}""";

        var result = await _services.GetRequiredService<IWhatsAppSignupGateway>().UnsubscribeAppAsync("222", MetaToken, Ct);

        Assert.True(result.Succeeded);
        var request = Assert.Single(_meta.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("https://graph.facebook.com/v24.0/222/subscribed_apps", request.Uri!.ToString());
        Assert.Equal($"Bearer {MetaToken}", request.Authorization);
        Assert.Null(request.Body);
        Assert.DoesNotContain(MetaToken, _logs.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWabaUnsubscribeErrorComesBackAsAFailureWithItsCode()
    {
        _meta.Status = HttpStatusCode.BadRequest;
        _meta.Body = """{"error":{"message":"Invalid parameter","code":100,"fbtrace_id":"trace"}}""";

        var result = await _services.GetRequiredService<IWhatsAppSignupGateway>().UnsubscribeAppAsync("222", MetaToken, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal((400, (int?)100), (result.Failure!.HttpStatus, result.Failure.Code));
    }

    [Fact]
    public async Task TheInstagramUnsubscribeIsADeleteOnTheIgUser()
    {
        _instagram.Body = """{"success":true}""";

        var result = await _services.GetRequiredService<IInstagramLoginGateway>().UnsubscribeAsync("9001", InstagramToken, Ct);

        Assert.True(result.Succeeded);
        var request = Assert.Single(_instagram.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("https://graph.instagram.com/v24.0/9001/subscribed_apps", request.Uri!.ToString());
        Assert.Equal($"Bearer {InstagramToken}", request.Authorization);
        Assert.Null(request.Body);
        Assert.DoesNotContain(InstagramToken, _logs.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheShopifyUninstallSendsAppUninstallWithTheStoreToken()
    {
        _shopify.Body = """{"data":{"appUninstall":{"app":{"id":"gid://shopify/App/1"},"userErrors":[]}}}""";

        await _services.GetRequiredService<IShopifyAdminGateway>().UninstallAppAsync(Shop, ShopifyToken, Ct);

        var request = Assert.Single(_shopify.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://tienda-a.myshopify.com/admin/api/2026-10/graphql.json", request.Uri!.ToString());
        Assert.Equal(ShopifyToken, request.AccessToken);
        Assert.Contains("appUninstall", request.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ShopifyToken, request.Uri!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(ShopifyToken, _logs.AllText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200, ShopifyGatewayFailure.Rejected, 200)]
    [InlineData(401, ShopifyGatewayFailure.Rejected, 401)]
    [InlineData(503, ShopifyGatewayFailure.Unreachable, 503)]
    public async Task AShopifyUninstallWithUserErrorsIsRejected(int status, ShopifyGatewayFailure kind, int expectedStatus)
    {
        _shopify.Status = (HttpStatusCode)status;
        _shopify.Body = """{"data":{"appUninstall":{"app":null,"userErrors":[{"field":null,"message":"nope","code":"X"}]}}}""";

        var error = await Assert.ThrowsAsync<ShopifyGatewayException>(() =>
            _services.GetRequiredService<IShopifyAdminGateway>().UninstallAppAsync(Shop, ShopifyToken, Ct));

        Assert.Equal((kind, (int?)expectedStatus), (error.Kind, error.Status));
    }
}
