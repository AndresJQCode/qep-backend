using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Buyers.Application;
using Modules.Buyers.Infrastructure;
using static Modules.Buyers.IntegrationTests.BuyersApiHarness;

namespace Modules.Buyers.IntegrationTests;

/// <summary>
/// <c>POST</c>, <c>GET</c> y <c>DELETE /buyer/session</c> de punta a punta. Necesitan Docker.
/// </summary>
public sealed class BuyerSessionApiTests
{
    private const string Email = "ana@correo.com";
    private const string Host = "acme.lulocrm.com";
    private const string OtherHost = "otra.lulocrm.com";
    private const string Verify = "buyers.email-verification-requested.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> LoginAsync(
        BuyersApi api,
        string email = Email,
        string password = "una-contrasena-larga",
        string host = Host,
        string? visitorIp = BuyersApi.AutoIp) =>
        api.PostAsync("/session", new { email, password }, host, visitorIp: visitorIp);

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

    private static async Task<string> LoginTokenAsync(BuyersApi api, string host = Host)
    {
        var response = await LoginAsync(api, host: host);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (string)(await JsonAsync(response))["sessionToken"]!;
    }

    private static async Task AssertSessionInvalidAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("store.buyer.session_invalid", (string?)(await JsonAsync(response))["code"]);
    }

    [Fact]
    public async Task LoginReturnsATokenThatReadsTheBuyer()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();

        var response = await LoginAsync(api);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var token = (string)body["sessionToken"]!;
        Assert.Equal(43, token.Length);
        Assert.Equal(Email, (string?)body["buyer"]!["email"]);
        var expiresAt = DateTimeOffset.Parse((string)body["expiresAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(expiresAt, DateTimeOffset.UtcNow.AddDays(30).AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30).AddMinutes(5));

        var read = await api.SendAsync(HttpMethod.Get, "/session", token);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(Email, (string?)(await JsonAsync(read))["email"]);

        Assert.Equal(1, await api.ScalarAsync<long>("SELECT count(*) FROM buyers.sessions WHERE token_hash <> $1", token));
        Assert.Equal(0, await api.ScalarAsync<long>("SELECT count(*) FROM buyers.sessions WHERE token_hash = $1", token));
    }

    [Fact]
    public async Task LoginNormalizesEmailCaseAndWhitespace()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();

        var response = await LoginAsync(api, email: "  ANA@Correo.COM ");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Email, (string?)(await JsonAsync(response))["buyer"]!["email"]);
    }

    [Fact]
    public async Task AWrongPasswordAndAnUnknownEmailGiveTheSame401()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();

        var wrong = await LoginAsync(api, password: "otra-contrasena-larga");
        var unknown = await LoginAsync(api, email: "nadie@correo.com");
        var malformed = await LoginAsync(api, email: "no-es-un-email");

        foreach (var response in new[] { wrong, unknown, malformed })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var expected = await JsonAsync(wrong);
        Assert.Equal("store.buyer.credentials_invalid", (string?)expected["code"]);
        foreach (var response in new[] { unknown, malformed })
        {
            var body = await JsonAsync(response);
            Assert.Equal((string?)expected["code"], (string?)body["code"]);
            Assert.Equal((string?)expected["title"], (string?)body["title"]);
        }
    }

    private static async Task AssertLockedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("store.buyer.login_locked", (string?)(await JsonAsync(response))["code"]);
        Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero);
    }

    // El bloqueo es por correo + IP: un tercero sólo se bloquea a sí mismo, y el dueño entra desde la suya.
    [Fact]
    public async Task FiveFailedLoginsFromOneIpLockOnlyThatIp()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await LoginAsync(api, password: "mala-contrasena-larga", visitorIp: "203.0.113.10")).StatusCode);
        }

        await AssertLockedAsync(await LoginAsync(api, visitorIp: "203.0.113.10"));
        Assert.Equal(0, await api.ScalarAsync<long>("SELECT count(*) FROM buyers.sessions"));

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(api, visitorIp: "203.0.113.20")).StatusCode);
    }

    // Cada petición lleva otra IP: el tope por correo frena un ataque repartido entre muchas.
    [Fact]
    public async Task FiftyFailedLoginsFromManyIpsLockTheEmailForEveryIp()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();

        for (var attempt = 0; attempt < 50; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(api, password: "mala-contrasena-larga")).StatusCode);
        }

        var locked = await LoginAsync(api);

        await AssertLockedAsync(locked);
        // Lo que falta de la hora, no la ventana de 15 minutos del par correo + IP.
        Assert.InRange(locked.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromMinutes(50), TimeSpan.FromHours(1));
        Assert.Equal(0, await api.ScalarAsync<long>("SELECT count(*) FROM buyers.sessions"));
    }

    private sealed class CountingHasher(IBuyerPasswordHasher inner) : IBuyerPasswordHasher
    {
        private int _verifies;

        public int Verifies => Volatile.Read(ref _verifies);

        public string Hash(string password) => inner.Hash(password);

        public BuyerPasswordCheck Verify(string? hash, string password)
        {
            Interlocked.Increment(ref _verifies);
            return inner.Verify(hash, password);
        }
    }

    // El intento se reserva antes de verificar, de forma atómica: leer el bloqueo y contar el fallo después dejaba pasar a las
    // peticiones concurrentes por encima del tope.
    [Fact]
    public async Task ConcurrentBadPasswordsFromOneIpNeverVerifyMoreThanTheLimit()
    {
        var hasher = new CountingHasher(new AspNetCoreBuyerPasswordHasher());
        await using var api = await OpenAsync(services =>
        {
            services.RemoveAll<IBuyerPasswordHasher>();
            services.AddSingleton<IBuyerPasswordHasher>(hasher);
        });
        await api.RegisterVerifiedAsync();
        var before = hasher.Verifies;

        // 10, el cupo por minuto de la ruta para una IP.
        var responses = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => LoginAsync(api, password: "mala-contrasena-larga", visitorIp: "203.0.113.40")));

        Assert.Equal(BuyerLoginLockout.MaxFailures, hasher.Verifies - before);
        Assert.Equal(BuyerLoginLockout.MaxFailures, responses.Count(response => response.StatusCode == HttpStatusCode.Unauthorized));
        Assert.Equal(10 - BuyerLoginLockout.MaxFailures, responses.Count(response => response.StatusCode == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task AnUnknownEmailLocksTheSameWay()
    {
        await using var api = await OpenAsync();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await LoginAsync(api, email: "nadie@correo.com", visitorIp: "203.0.113.50")).StatusCode);
        }

        await AssertLockedAsync(await LoginAsync(api, email: " Nadie@Correo.com ", visitorIp: "203.0.113.50"));
    }

    [Fact]
    public async Task ACorrectPasswordClearsTheFailures()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();

        for (var round = 0; round < 2; round++)
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                Assert.Equal(
                    HttpStatusCode.Unauthorized,
                    (await LoginAsync(api, password: "mala-contrasena-larga", visitorIp: "203.0.113.60")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.OK, (await LoginAsync(api, visitorIp: "203.0.113.60")).StatusCode);
        }
    }

    [Fact]
    public async Task AnUnverifiedAccountWithTheRightPasswordIs403AndQueuesNothing()
    {
        await using var api = await OpenAsync();
        (await api.PostAsync(
            "/register",
            new { email = Email, password = "una-contrasena-larga", acceptsDataPolicy = true, turnstileToken = "ok", profile = (object?)null }))
            .EnsureSuccessStatusCode();
        var queued = (await api.OutboxPayloadsAsync(Verify)).Count;

        var response = await LoginAsync(api);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("store.buyer.email_not_verified", (string?)(await JsonAsync(response))["code"]);
        Assert.Equal(queued, (await api.OutboxPayloadsAsync(Verify)).Count);
        Assert.Equal(0, await api.ScalarAsync<long>("SELECT count(*) FROM buyers.sessions"));
    }

    [Fact]
    public async Task AnUnverifiedAccountWithTheWrongPasswordIs401()
    {
        await using var api = await OpenAsync();
        (await api.PostAsync(
            "/register",
            new { email = Email, password = "una-contrasena-larga", acceptsDataPolicy = true, turnstileToken = "ok", profile = (object?)null }))
            .EnsureSuccessStatusCode();

        var response = await LoginAsync(api, password: "otra-contrasena-larga");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("store.buyer.credentials_invalid", (string?)(await JsonAsync(response))["code"]);
    }

    [Fact]
    public async Task EmptyCredentialsAre422()
    {
        await using var api = await OpenAsync();

        var response = await api.PostAsync("/session", new { email = "", password = "" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", (string?)(await JsonAsync(response))["code"]);
    }

    [Fact]
    public async Task ASessionIsRejectedOnAnotherHost()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();
        var token = await LoginTokenAsync(api);

        await AssertSessionInvalidAsync(await api.SendAsync(HttpMethod.Get, "/session", token, OtherHost));
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, "/session", token)).StatusCode);
    }

    [Fact]
    public async Task AMissingOrUnknownTokenIs401()
    {
        await using var api = await OpenAsync();

        await AssertSessionInvalidAsync(await api.SendAsync(HttpMethod.Get, "/session"));
        await AssertSessionInvalidAsync(await api.SendAsync(HttpMethod.Get, "/session", "desconocido"));
        await AssertSessionInvalidAsync(await api.SendAsync(HttpMethod.Get, "/session", new string('a', 500)));
    }

    [Fact]
    public async Task LogoutRevokesAndIsIdempotent()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();
        var token = await LoginTokenAsync(api);

        var first = await api.SendAsync(HttpMethod.Delete, "/session", token);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        await AssertSessionInvalidAsync(await api.SendAsync(HttpMethod.Get, "/session", token));
        Assert.Equal(HttpStatusCode.NoContent, (await api.SendAsync(HttpMethod.Delete, "/session", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await api.SendAsync(HttpMethod.Delete, "/session")).StatusCode);
        Assert.Equal("logout", await api.ScalarAsync<string>("SELECT revoked_reason FROM buyers.sessions"));
    }

    [Fact]
    public async Task LogoutOnAnotherHostDoesNotRevoke()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();
        var token = await LoginTokenAsync(api);

        var response = await api.SendAsync(HttpMethod.Delete, "/session", token, OtherHost);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, "/session", token)).StatusCode);
    }

    [Fact]
    public async Task AnIdleSessionIs401()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();
        var token = await LoginTokenAsync(api);
        await api.ScalarAsync<long>("UPDATE buyers.sessions SET last_seen_at = last_seen_at - interval '8 days'");

        await AssertSessionInvalidAsync(await api.SendAsync(HttpMethod.Get, "/session", token));
    }

    [Fact]
    public async Task ASessionOfADeletedAccountIs401()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();
        var token = await LoginTokenAsync(api);
        await api.ScalarAsync<long>("DELETE FROM buyers.accounts");

        await AssertSessionInvalidAsync(await api.SendAsync(HttpMethod.Get, "/session", token));
    }

    [Fact]
    public async Task EveryBuyerResponseIsNoStore()
    {
        await using var api = await OpenAsync();
        await api.RegisterVerifiedAsync();

        var login = await LoginAsync(api);
        var token = (string)(await JsonAsync(login))["sessionToken"]!;
        var read = await api.SendAsync(HttpMethod.Get, "/session", token);
        var rejected = await api.SendAsync(HttpMethod.Get, "/session");

        Assert.True(login.Headers.CacheControl?.NoStore);
        Assert.True(read.Headers.CacheControl?.NoStore);
        Assert.True(rejected.Headers.CacheControl?.NoStore);
    }
}
