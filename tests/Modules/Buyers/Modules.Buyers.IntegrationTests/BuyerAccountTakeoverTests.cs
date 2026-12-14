using System.Net;
using System.Text.Json.Nodes;
using static Modules.Buyers.IntegrationTests.BuyersApiHarness;

namespace Modules.Buyers.IntegrationTests;

/// <summary>
/// Pre-secuestro de la cuenta: quien registra primero el correo de otra persona no puede dejar su contraseña en una cuenta que la
/// víctima verifica. Los tres órdenes posibles, de punta a punta. Necesitan Docker.
/// </summary>
public sealed class BuyerAccountTakeoverTests
{
    private const string Email = "ana@correo.com";
    private const string VictimPassword = "contrasena-de-ana-1";
    private const string AttackerPassword = "contrasena-del-atacante-1";
    private const string Verify = "buyers.email-verification-requested.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> RegisterAsync(BuyersApi api, string password) =>
        api.PostAsync(
            "/register",
            new { email = Email, password, acceptsDataPolicy = true, turnstileToken = "token-ok", profile = (object?)null });

    private static async Task<string> LatestTokenAsync(BuyersApi api) =>
        (await api.OutboxPayloadsAsync(Verify)).Last(payload => (string?)payload["email"] == Email)["token"]!.GetValue<string>();

    private static Task<HttpResponseMessage> VerifyAsync(BuyersApi api, string token, string password) =>
        api.PostAsync("/email/verify", new { token, password });

    private static Task<HttpResponseMessage> LoginAsync(BuyersApi api, string password) =>
        api.PostAsync("/session", new { email = Email, password });

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (string?)(await JsonAsync(response))["code"]);
    }

    // Caracterización: ya era verde antes del arreglo porque el registro de la víctima reemplaza el hash y el emisor invalida el
    // token del atacante.
    [Fact]
    public async Task AVictimWhoRegistersAfterTheAttackerKeepsTheirOwnPassword()
    {
        await using var api = await OpenAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAsync(api, AttackerPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAsync(api, VictimPassword)).StatusCode);

        var verified = await VerifyAsync(api, await LatestTokenAsync(api), VictimPassword);

        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        await AssertCodeAsync(await LoginAsync(api, AttackerPassword), HttpStatusCode.Unauthorized, "store.buyer.credentials_invalid");
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(api, VictimPassword)).StatusCode);
    }

    [Fact]
    public async Task AnAttackerWhoRegistersAfterTheVictimCannotTakeTheAccountWhenSheVerifies()
    {
        await using var api = await OpenAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAsync(api, VictimPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAsync(api, AttackerPassword)).StatusCode);

        var verified = await VerifyAsync(api, await LatestTokenAsync(api), VictimPassword);

        await AssertCodeAsync(verified, HttpStatusCode.UnprocessableEntity, "store.buyer.password_incorrect");
        await AssertCodeAsync(await LoginAsync(api, AttackerPassword), HttpStatusCode.Forbidden, "store.buyer.email_not_verified");
    }

    [Fact]
    public async Task AVerificationLinkTheVictimDidNotRequestDoesNotActivateTheAttackersPassword()
    {
        await using var api = await OpenAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAsync(api, AttackerPassword)).StatusCode);

        var verified = await VerifyAsync(api, await LatestTokenAsync(api), VictimPassword);

        await AssertCodeAsync(verified, HttpStatusCode.UnprocessableEntity, "store.buyer.password_incorrect");
        Assert.False(await api.ScalarAsync<bool>("SELECT email_verified_at IS NOT NULL FROM buyers.accounts WHERE email = $1", Email));
        await AssertCodeAsync(await LoginAsync(api, AttackerPassword), HttpStatusCode.Forbidden, "store.buyer.email_not_verified");
    }
}
