using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Buyers.Application;
using Modules.Buyers.Infrastructure.Signup;
using Modules.Store.Application;
using Npgsql;
using static Modules.Store.IntegrationTests.PublicStoreFixture;

namespace Modules.Store.IntegrationTests;

/// <summary>
/// El pedido conectado a las cuentas de comprador (D7): el alta viaja como mensaje durable del outbox que commitea con la solicitud,
/// y actualizar el perfil corre después del commit. Con la API real y Postgres; sólo Turnstile es falso. Necesitan Docker.
/// </summary>
public sealed class PublicOrderBuyerAccountApiTests
{
    private const string StoreName = "Café Origen";
    private const string Password = "contraseña-de-prueba-123";

    private static int _ipCounter;

    private static string NextIp() => $"198.51.100.{(Interlocked.Increment(ref _ipCounter) % 250) + 1}";

    internal sealed record Rig(PublicStoreFixture Fixture, Guid Variant, Guid Department, Guid City) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Fixture.DisposeAsync();

        private string ConnectionString =>
            Fixture.Settings.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;

        /// <summary>El <c>payload</c> crudo de cada mensaje de alta del outbox, en orden de llegada.</summary>
        public Task<IReadOnlyList<string>> SignupPayloadsAsync() =>
            TextsAsync(
                "SELECT payload::text FROM platform.outbox_messages WHERE event_name = @name ORDER BY occurred_at, id",
                StoreIntegrationEvents.BuyerSignupRequested);

        public async Task<IReadOnlyList<string>> TextsAsync(string sql, string? name = null)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand(sql, connection);
            if (name is not null)
            {
                command.Parameters.AddWithValue("name", name);
            }

            var texts = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                texts.Add(reader.GetString(0));
            }

            return texts;
        }

        /// <summary>Corre una pasada del worker de Buyers que consume las altas (los de fondo están apagados).</summary>
        public Task DrainBuyerSignupsAsync() =>
            ActivatorUtilities.CreateInstance<BuyerSignupRequestedWorker>(Fixture.Settings.Factory.Services)
                .DrainAsync(TestContext.Current.CancellationToken);

        public Task<IReadOnlyList<string>> OutboxAsync(string eventName) =>
            TextsAsync("SELECT payload::text FROM platform.outbox_messages WHERE event_name = @name ORDER BY occurred_at, id", eventName);

        public async Task<string?> ScalarTextAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand(sql, connection);
            return (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))?.ToString();
        }

        public async Task<HttpResponseMessage> PostBuyerAsync(string path, object body, string? session = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Url($"/buyer{path}")) { Content = JsonContent.Create(body) };
            request.Headers.Add("X-Qep-Visitor-Ip", NextIp());
            if (session is not null)
            {
                request.Headers.Add("X-Qep-Buyer-Session", session);
            }

            return await Fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        }

        /// <summary>Registra una cuenta por la ruta real y devuelve el token de verificación que el outbox lleva para ella.</summary>
        public async Task<string> RegisterAsync(string email, string password = "una-contrasena-larga")
        {
            var registered = await PostBuyerAsync(
                "/register", new { email, password, acceptsDataPolicy = true, turnstileToken = "ok", profile = (object?)null });
            Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
            return (await OutboxAsync(BuyerIntegrationEvents.EmailVerificationRequested))
                .Select(payload => JsonNode.Parse(payload)!)
                .Last(payload => (string?)payload["email"] == email)["token"]!.GetValue<string>();
        }

        /// <summary>Deja una cuenta verificada (registro y verificación por las rutas reales).</summary>
        public async Task RegisterVerifiedAsync(string email, string password = "una-contrasena-larga")
        {
            var token = await RegisterAsync(email, password);
            var verified = await PostBuyerAsync("/email/verify", new { token, password });
            Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        public async Task<long> CountAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand(sql, connection);
            return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        }
    }

    internal static async Task<Rig> OpenRigAsync(
        Action<IServiceCollection>? configure = null,
        string[]? salesCountries = null,
        Action<Dictionary<string, object?>>? settings = null)
    {
        var fixture = await OpenAsync(
            (_, body) =>
            {
                body["name"] = StoreName;
                if (salesCountries is not null)
                {
                    body["salesCountries"] = salesCountries;
                }

                settings?.Invoke(body);
            },
            configureServices: services =>
            {
                services.RemoveAll<ICaptchaVerifier>();
                services.AddSingleton<ICaptchaVerifier>(new FakeCaptchaVerifier());
                services.RemoveAll<IBuyerCaptcha>();
                services.AddSingleton<IBuyerCaptcha>(new PassingBuyerCaptcha());
                // Los workers de Buyers sondean solos; las pruebas drenan a mano para ser deterministas.
                foreach (var descriptor in services
                    .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                        && descriptor.ImplementationType?.Namespace?.StartsWith("Modules.Buyers", StringComparison.Ordinal) == true)
                    .ToList())
                {
                    services.Remove(descriptor);
                }

                configure?.Invoke(services);
            });
        var (_, variant) = await fixture.CreateProductAsync("Camiseta", "CAM-S", Prices(10_000m));

        var departments = await fixture.GetJsonAsync("/geography/departments");
        foreach (var department in departments["items"]!.AsArray())
        {
            var departmentId = (Guid)department!["id"]!;
            var cities = await fixture.GetJsonAsync($"/geography/departments/{departmentId}/cities");
            var first = cities["items"]!.AsArray().FirstOrDefault();
            if (first is not null)
            {
                return new Rig(fixture, variant, departmentId, (Guid)first["id"]!);
            }
        }

        throw new InvalidOperationException("The geography seed has no city.");
    }

    private sealed class PassingBuyerCaptcha : IBuyerCaptcha
    {
        public Task<bool> VerifyAsync(string token, string visitorIp, string host, CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }

    internal static Dictionary<string, object?> Billing(Rig rig, string email = "ana@test.co") => new()
    {
        ["name"] = "Ana Pérez",
        ["identificationType"] = "CC",
        ["identificationNumber"] = "123456",
        ["phone"] = "3001234567",
        ["email"] = email,
        ["address"] = "Calle 1 # 2-3",
        ["country"] = "CO",
        ["departmentId"] = rig.Department,
        ["cityId"] = rig.City,
        ["cityName"] = null,
    };

    internal static Dictionary<string, object?> Body(Rig rig, Action<Dictionary<string, object?>>? tweak = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["clientRequestId"] = Guid.CreateVersion7(),
            ["turnstileToken"] = "token",
            ["currency"] = "COP",
            ["paymentMethod"] = "CashOnDelivery",
            ["billing"] = Billing(rig),
            ["shipping"] = null,
            ["note"] = null,
            ["acceptsDataPolicy"] = true,
            ["lines"] = new[] { new { variantId = rig.Variant, quantity = 1 } },
        };
        tweak?.Invoke(body);
        return body;
    }

    private static Dictionary<string, object?> WithAccount(Rig rig, string password = Password, string email = "ana@test.co") =>
        Body(rig, body =>
        {
            body["billing"] = Billing(rig, email);
            body["createAccount"] = new { password, acceptsDataPolicy = true };
        });

    internal static async Task<HttpResponseMessage> SubmitAsync(Rig rig, object body, string? visitorIp = null, string? session = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("/order-requests")) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Qep-Visitor-Ip", visitorIp ?? NextIp());
        if (session is not null)
        {
            request.Headers.Add("X-Qep-Buyer-Session", session);
        }

        return await rig.Fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
    }

    internal static async Task<JsonNode> CreatedAsync(HttpResponseMessage response)
    {
        var json = await JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.Created, json.ToJsonString());
        return json;
    }

    /// <summary>Mismos campos del recibo salvo id y número. El total se compara como número: el releído trae la escala de la columna.</summary>
    private static void AssertSameReceiptShape(JsonNode expected, JsonNode actual)
    {
        Assert.Equal(
            ["buyerSessionRejected", "currency", "id", "number", "paymentMethod", "pickupPoint", "total", "transfer"],
            actual.AsObject().Select(property => property.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal((decimal)expected["total"]!, (decimal)actual["total"]!);
        Assert.Equal((string)expected["currency"]!, (string)actual["currency"]!);
        Assert.Equal((bool)expected["buyerSessionRejected"]!, (bool)actual["buyerSessionRejected"]!);
    }

    [Fact]
    public async Task TheSignupMessageCarriesAHashAndNeverThePlaintext()
    {
        await using var rig = await OpenRigAsync();

        await CreatedAsync(await SubmitAsync(rig, WithAccount(rig)));

        var payloadJson = Assert.Single(await rig.SignupPayloadsAsync());
        Assert.DoesNotContain(Password, payloadJson, StringComparison.Ordinal);
        var payload = JsonNode.Parse(payloadJson)!.AsObject();
        Assert.False(payload.ContainsKey("password"));
        var hash = (string)payload["passwordHash"]!;
        var hasher = rig.Fixture.Settings.Factory.Services.GetRequiredService<IBuyerPasswordHasher>();
        Assert.NotEqual(BuyerPasswordCheck.Failed, hasher.Verify(hash, Password));

        foreach (var row in await rig.TextsAsync("SELECT row_to_json(t)::text FROM store.order_consents t"))
        {
            Assert.DoesNotContain(Password, row, StringComparison.Ordinal);
        }

        foreach (var row in await rig.TextsAsync("SELECT row_to_json(t)::text FROM audit.entries t"))
        {
            Assert.DoesNotContain(Password, row, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheSignupMessageCommitsWithTheOrder()
    {
        await using var rig = await OpenRigAsync();
        var body = WithAccount(rig, email: "  Ana.Perez@Test.CO ");

        var receipt = await CreatedAsync(await SubmitAsync(rig, body, visitorIp: "203.0.113.77"));

        var payload = JsonNode.Parse(Assert.Single(await rig.SignupPayloadsAsync()))!;
        Assert.Equal((Guid)receipt["id"]!, (Guid)payload["orderId"]!);
        Assert.Equal((Guid)body["clientRequestId"]!, (Guid)payload["clientRequestId"]!);
        Assert.Equal(Tenant, (Guid)payload["tenantId"]!);
        // Review Focus 2: el email de ingreso sale normalizado igual que en el registro.
        Assert.Equal("ana.perez@test.co", (string)payload["email"]!);
        Assert.Equal(PublicStoreFixture.Host, (string)payload["storeHost"]!);
        Assert.Equal(StoreName, (string)payload["storeName"]!);
        Assert.Equal("203.0.113.77", (string)payload["visitorIp"]!);
        Assert.Equal("Ana Pérez", (string)payload["billing"]!["name"]!);
        Assert.Null(payload["shipping"]);
    }

    [Fact]
    public async Task ARetryWithTheSameClientRequestIdDoesNotSignUpTwice()
    {
        await using var rig = await OpenRigAsync();
        var body = WithAccount(rig);

        var first = await CreatedAsync(await SubmitAsync(rig, body));
        var second = await CreatedAsync(await SubmitAsync(rig, body));

        Assert.Equal((Guid)first["id"]!, (Guid)second["id"]!);
        Assert.Equal((string)first["number"]!, (string)second["number"]!);
        AssertSameReceiptShape(first, second);
        Assert.False((bool)second["buyerSessionRejected"]!);
        Assert.Single(await rig.SignupPayloadsAsync());

        await rig.DrainBuyerSignupsAsync();
        await rig.DrainBuyerSignupsAsync();

        Assert.Equal(1, await rig.CountAsync("SELECT count(*) FROM buyers.accounts"));
        Assert.Single(await rig.OutboxAsync(BuyerIntegrationEvents.EmailVerificationRequested));
    }

    [Fact]
    public async Task CreateAccountCreatesAnUnverifiedAccountWithTheOrderBlocks()
    {
        await using var rig = await OpenRigAsync();

        await CreatedAsync(await SubmitAsync(rig, WithAccount(rig), visitorIp: "203.0.113.41"));
        await rig.DrainBuyerSignupsAsync();

        Assert.Equal(1, await rig.CountAsync("SELECT count(*) FROM buyers.accounts WHERE email = 'ana@test.co' AND email_verified_at IS NULL"));
        var profile = JsonNode.Parse((await rig.ScalarTextAsync("SELECT data::text FROM buyers.profiles"))!)!;
        Assert.Equal("Ana Pérez", (string)profile["billing"]!["name"]!);
        Assert.Equal("ana@test.co", (string)profile["billing"]!["email"]!);
        Assert.Equal(rig.City, (Guid)profile["billing"]!["cityId"]!);
        Assert.Null(profile["shipping"]);
        Assert.True((bool)profile["shippingSameAsBilling"]!);
        // El consentimiento del alta queda pendiente en la cuenta: buyers.consents no recibe nada hasta verificar el correo.
        Assert.Equal(0, await rig.CountAsync("SELECT count(*) FROM buyers.consents"));
        var verify = JsonNode.Parse(Assert.Single(await rig.OutboxAsync(BuyerIntegrationEvents.EmailVerificationRequested)))!;
        Assert.Equal(StoreName, (string)verify["storeName"]!);

        var verified = await rig.PostBuyerAsync("/email/verify", new { token = (string)verify["token"]!, password = Password });
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        Assert.Equal(PublicStoreFixture.Host, await rig.ScalarTextAsync("SELECT store_host FROM buyers.consents"));
        Assert.Equal("203.0.113.41", await rig.ScalarTextAsync("SELECT visitor_ip FROM buyers.consents"));
    }

    [Fact]
    public async Task CreateAccountStoresASpanishNieProfile()
    {
        await using var rig = await OpenRigAsync(salesCountries: ["CO", "ES"]);

        await CreatedAsync(await SubmitAsync(rig, WithSpanishNie(rig, WithAccount(rig)), visitorIp: "203.0.113.42"));
        await rig.DrainBuyerSignupsAsync();

        Assert.Equal(1, await rig.CountAsync("SELECT count(*) FROM buyers.accounts WHERE email = 'ana@test.co' AND email_verified_at IS NULL"));
        Assert.Equal("NIE", await rig.ScalarTextAsync("SELECT data->'billing'->>'identificationType' FROM buyers.profiles"));
        Assert.Equal("ES", await rig.ScalarTextAsync("SELECT data->'billing'->>'country' FROM buyers.profiles"));
    }

    [Fact]
    public async Task TheReceiptIsTheSameWhetherTheEmailHasAnAccountOrNot()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("verificada@test.co");
        var hashBefore = await rig.ScalarTextAsync("SELECT password_hash FROM buyers.accounts WHERE email = 'verificada@test.co'");

        var fresh = await CreatedAsync(await SubmitAsync(rig, WithAccount(rig, email: "nueva@test.co")));
        var existing = await CreatedAsync(await SubmitAsync(rig, WithAccount(rig, email: "verificada@test.co")));

        AssertSameReceiptShape(fresh, existing);
        await rig.DrainBuyerSignupsAsync();
        Assert.Single(await rig.OutboxAsync(BuyerIntegrationEvents.ExistingAccountNotice));
        Assert.Equal(hashBefore, await rig.ScalarTextAsync("SELECT password_hash FROM buyers.accounts WHERE email = 'verificada@test.co'"));
    }

    [Fact]
    public async Task AnUnverifiedEmailFromCheckoutReplacesPasswordAndProfileAndResendsVerification()
    {
        await using var rig = await OpenRigAsync();
        var oldToken = await rig.RegisterAsync("ana@test.co");

        await CreatedAsync(await SubmitAsync(rig, WithAccount(rig)));
        await rig.DrainBuyerSignupsAsync();

        var messageHash = (string)JsonNode.Parse(Assert.Single(await rig.SignupPayloadsAsync()))!["passwordHash"]!;
        Assert.Equal(messageHash, await rig.ScalarTextAsync("SELECT password_hash FROM buyers.accounts WHERE email = 'ana@test.co'"));
        Assert.Equal("Ana Pérez", await rig.ScalarTextAsync("SELECT data->'billing'->>'name' FROM buyers.profiles"));
        Assert.Equal(2, (await rig.OutboxAsync(BuyerIntegrationEvents.EmailVerificationRequested)).Count);
        var stale = await rig.PostBuyerAsync("/email/verify", new { token = oldToken, password = Password });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.StatusCode);
        Assert.Equal("store.buyer.token_invalid", (string)(await JsonAsync(stale))["code"]!);
    }

    [Fact]
    public async Task TwoSimultaneousSubmissionsOfTheSameIdLeaveOneSignupMessage()
    {
        await using var rig = await OpenRigAsync();
        var body = WithAccount(rig);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SubmitAsync(rig, body)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Equal(1, await rig.CountAsync("SELECT count(*) FROM quotations.orders"));
        Assert.Single(await rig.SignupPayloadsAsync());
    }

    [Fact]
    public async Task AShortCreateAccountPasswordIs422BeforeTheOrderIsAccepted()
    {
        await using var rig = await OpenRigAsync();

        var shortPassword = await SubmitAsync(rig, WithAccount(rig, password: "corta-123"));
        var noPolicy = await SubmitAsync(rig, Body(rig, body => body["createAccount"] = new { password = Password, acceptsDataPolicy = false }));
        var withSession = await SubmitAsync(
            rig, Body(rig, body => { body["createAccount"] = new { password = Password, acceptsDataPolicy = true }; body["updateProfile"] = true; }));

        await AssertValidationAsync(shortPassword, "createAccount.password");
        await AssertValidationAsync(noPolicy, "createAccount.acceptsDataPolicy");
        await AssertValidationAsync(withSession, "createAccount");
        Assert.Equal(0, await rig.CountAsync("SELECT count(*) FROM quotations.orders"));
        Assert.Empty(await rig.SignupPayloadsAsync());
    }

    private static async Task AssertValidationAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var json = await JsonAsync(response);
        Assert.Equal("validation.failed", (string)json["code"]!);
        Assert.True(json["errors"]!.AsObject().ContainsKey(field), json.ToJsonString());
    }

    private sealed class ThrowingBuyerAccounts : IStoreBuyerAccounts
    {
        public string HashPassword(string password) => throw new InvalidOperationException("hasher down");

        public Task<bool> ReplaceProfileAsync(
            string host, string? sessionToken, PublicBillingInput billing, PublicShippingInput? shipping, bool keepSavedShipping,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("buyers down");

        public Task<Guid?> ResolveAccountIdAsync(string host, string? sessionToken, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("buyers down");

        public Task<Guid?> FindVerifiedAccountIdAsync(string email, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("buyers down");
    }

    [Fact]
    public async Task ABuyerFailureDoesNotFailTheOrder()
    {
        await using var rig = await OpenRigAsync(services =>
        {
            services.RemoveAll<IStoreBuyerAccounts>();
            services.AddSingleton<IStoreBuyerAccounts>(new ThrowingBuyerAccounts());
        });

        // D6 no deja pedir las dos cosas a la vez: un pedido para cada método.
        var withAccount = await CreatedAsync(await SubmitAsync(rig, WithAccount(rig)));
        var withProfile = await CreatedAsync(await SubmitAsync(rig, Body(rig, body => body["updateProfile"] = true), session: "cualquier-token"));

        Assert.EndsWith("0001", (string)withAccount["number"]!, StringComparison.Ordinal);
        Assert.False((bool)withAccount["buyerSessionRejected"]!);
        Assert.EndsWith("0002", (string)withProfile["number"]!, StringComparison.Ordinal);
        Assert.False((bool)withProfile["buyerSessionRejected"]!);
        Assert.Empty(await rig.SignupPayloadsAsync());
        Assert.Equal(2, await rig.CountAsync("SELECT count(*) FROM quotations.orders"));
    }

    internal static async Task<string> LoginAsync(Rig rig, string email = "ana@test.co", string password = "una-contrasena-larga")
    {
        var response = await rig.PostBuyerAsync("/session", new { email, password });
        var json = await JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, json.ToJsonString());
        return (string)json["sessionToken"]!;
    }

    private static async Task<JsonNode> BuyerAsync(Rig rig, string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/buyer/session"));
        request.Headers.Add("X-Qep-Buyer-Session", session);
        var response = await rig.Fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        var json = await JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, json.ToJsonString());
        return json;
    }

    /// <summary>Cambia la facturación del cuerpo a España con NIE; el envío (si hay) sigue en Colombia.</summary>
    private static Dictionary<string, object?> WithSpanishNie(Rig rig, Dictionary<string, object?> body)
    {
        var billing = (Dictionary<string, object?>)body["billing"]!;
        billing["identificationType"] = "NIE";
        billing["identificationNumber"] = "X1234567L";
        billing["country"] = "ES";
        billing["phone"] = "612345678";
        billing["departmentId"] = null;
        billing["cityId"] = null;
        billing["cityName"] = "Madrid";
        return body;
    }

    private static Dictionary<string, object?> UpdatingProfile(Rig rig) => Body(rig, body =>
    {
        var billing = Billing(rig, email: "facturas@empresa.co");
        billing["name"] = "Ana María Pérez";
        billing["identificationType"] = "cc";
        body["billing"] = billing;
        body["shipping"] = new Dictionary<string, object?>
        {
            ["recipientName"] = "Luis Gómez",
            ["phone"] = "3007654321",
            ["address"] = "Carrera 9 # 8-7",
            ["country"] = "CO",
            ["departmentId"] = rig.Department,
            ["cityId"] = rig.City,
            ["cityName"] = null,
        };
        body["updateProfile"] = true;
    });

    [Fact]
    public async Task UpdateProfileReplacesTheProfileWithTheOrderBlocks()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);

        var receipt = await CreatedAsync(await SubmitAsync(rig, UpdatingProfile(rig), session: session));

        Assert.False((bool)receipt["buyerSessionRejected"]!);
        var buyer = await BuyerAsync(rig, session);
        // El email de ingreso no cambia; el de facturación del perfil sí.
        Assert.Equal("ana@test.co", (string)buyer["email"]!);
        var profile = buyer["profile"]!;
        Assert.Equal("Ana María Pérez", (string)profile["billing"]!["name"]!);
        Assert.Equal("facturas@empresa.co", (string)profile["billing"]!["email"]!);
        Assert.Equal("CC", (string)profile["billing"]!["identificationType"]!);
        Assert.Equal("Luis Gómez", (string)profile["shipping"]!["recipientName"]!);
        Assert.False((bool)profile["shippingSameAsBilling"]!);
        Assert.Empty(await rig.SignupPayloadsAsync());
    }

    // Spec 2026-12-14 (correo opcional, D2): la cuenta siempre tiene correo, así que el perfil nunca queda sin él.
    private static Task<Rig> OpenRigWithOptionalEmailAsync() =>
        OpenRigAsync(settings: body => body["checkoutFields"] = new { emailRequired = false });

    private static Dictionary<string, object?> UpdatingProfileWithoutEmail(Rig rig, string name)
    {
        var body = UpdatingProfile(rig);
        var billing = (Dictionary<string, object?>)body["billing"]!;
        billing["email"] = null;
        billing["name"] = name;
        return body;
    }

    [Fact]
    public async Task UpdateProfileWithoutEmailKeepsTheSavedProfileEmail()
    {
        await using var rig = await OpenRigWithOptionalEmailAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);
        await CreatedAsync(await SubmitAsync(rig, UpdatingProfile(rig), session: session));

        var receipt = await CreatedAsync(await SubmitAsync(rig, UpdatingProfileWithoutEmail(rig, "Ana Sin Correo"), session: session));

        Assert.False((bool)receipt["buyerSessionRejected"]!);
        var profile = (await BuyerAsync(rig, session))["profile"]!;
        Assert.Equal("Ana Sin Correo", (string)profile["billing"]!["name"]!);
        Assert.Equal("facturas@empresa.co", (string)profile["billing"]!["email"]!);
    }

    [Fact]
    public async Task UpdateProfileWithoutEmailAndWithoutProfileUsesTheAccountEmail()
    {
        await using var rig = await OpenRigWithOptionalEmailAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);

        var receipt = await CreatedAsync(await SubmitAsync(rig, UpdatingProfileWithoutEmail(rig, "Ana Sin Correo"), session: session));

        Assert.False((bool)receipt["buyerSessionRejected"]!);
        var profile = (await BuyerAsync(rig, session))["profile"]!;
        Assert.Equal("Ana Sin Correo", (string)profile["billing"]!["name"]!);
        Assert.Equal("ana@test.co", (string)profile["billing"]!["email"]!);
    }

    // Spec 2026-12-14 (documento opcional, D4 y D5): la cuenta sí admite un perfil sin documento.
    private static Task<Rig> OpenRigWithOptionalDocumentAsync() =>
        OpenRigAsync(settings: body => body["checkoutFields"] = new { documentRequired = false });

    private static Dictionary<string, object?> WithoutDocument(Dictionary<string, object?> body)
    {
        var billing = (Dictionary<string, object?>)body["billing"]!;
        billing["identificationType"] = null;
        billing["identificationNumber"] = null;
        return body;
    }

    private static object AccountProfile(Rig rig) => new
    {
        billing = new
        {
            name = "Ana Pérez",
            identificationType = (string?)null,
            identificationNumber = (string?)null,
            phone = "3001234567",
            email = "ana@test.co",
            address = "Calle 1 # 2-3",
            country = "CO",
            departmentId = rig.Department,
            cityId = rig.City,
            cityName = (string?)null,
        },
        shipping = (object?)null,
        shippingSameAsBilling = true,
    };

    private static HttpRequestMessage PutProfile(object body, string session)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, Url("/buyer/profile")) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Qep-Visitor-Ip", NextIp());
        request.Headers.Add("X-Qep-Buyer-Session", session);
        return request;
    }

    [Fact]
    public async Task TheAccountProfileSavesWithoutDocumentWhenTheStoreMakesItOptional()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);
        var body = AccountProfile(rig);

        using var request = PutProfile(body, session);
        var response = await rig.Fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        await Qep.Testing.ApiEvidence.WriteAsync("buyer_profile_without_document_when_optional.json", request, body, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var billing = (await BuyerAsync(rig, session))["profile"]!["billing"]!;
        Assert.Null(billing["identificationType"]);
        Assert.Null(billing["identificationNumber"]);
        Assert.Equal("ana@test.co", (string)billing["email"]!);
    }

    [Fact]
    public async Task TheAccountProfileWithoutDocumentIs422WhenTheStoreRequiresIt()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);

        using var request = PutProfile(AccountProfile(rig), session);
        var response = await rig.Fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);

        await AssertValidationAsync(response, "billing.identificationNumber");
    }

    [Fact]
    public async Task UpdateProfileFromAnOrderWithoutDocumentSavesItWithoutDocument()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);

        var receipt = await CreatedAsync(await SubmitAsync(rig, WithoutDocument(UpdatingProfile(rig)), session: session));

        Assert.False((bool)receipt["buyerSessionRejected"]!);
        var billing = (await BuyerAsync(rig, session))["profile"]!["billing"]!;
        Assert.Equal("Ana María Pérez", (string)billing["name"]!);
        Assert.Null(billing["identificationType"]);
        Assert.Null(billing["identificationNumber"]);
    }

    [Fact]
    public async Task CreateAccountFromAnOrderWithoutDocumentKeepsTheProfile()
    {
        await using var rig = await OpenRigWithOptionalDocumentAsync();

        await CreatedAsync(await SubmitAsync(rig, WithoutDocument(WithAccount(rig))));
        await rig.DrainBuyerSignupsAsync();

        var profile = JsonNode.Parse((await rig.ScalarTextAsync("SELECT data::text FROM buyers.profiles"))!)!;
        Assert.Equal("Ana Pérez", (string)profile["billing"]!["name"]!);
        Assert.Null(profile["billing"]!["identificationType"]);
        Assert.Null(profile["billing"]!["identificationNumber"]);
    }

    // Spec 2026-12-13 (recoger en tienda): un pedido de recogida no trae envío, y eso no es «envío igual a la facturación»: la
    // dirección de envío guardada se queda como estaba.
    [Fact]
    public async Task UpdateProfileFromAPickupOrderKeepsTheSavedShipping()
    {
        await using var rig = await OpenRigAsync(settings: body =>
        {
            body["deliveryMethods"] = new { homeDelivery = true, storePickup = true };
            body["paymentMethods"] = new { cashOnDelivery = true, transfer = false, payInStore = true };
            body["pickupPoints"] = new[]
            {
                new
                {
                    id = (Guid?)null,
                    name = "Bodega Centro",
                    address = "100 Biscayne Blvd",
                    country = "US",
                    departmentId = (Guid?)null,
                    cityId = (Guid?)null,
                    cityName = "Miami",
                    schedule = "Lunes a viernes 8:00 a 17:00",
                    isActive = true,
                },
            };
        });
        var pointId = (Guid)(await JsonAsync(await rig.Fixture.Settings.GetAsync()))["pickupPoints"]![0]!["id"]!;
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);
        Dictionary<string, object?> PickingUp(string name) => Body(rig, body =>
        {
            var billing = Billing(rig);
            billing["name"] = name;
            body["billing"] = billing;
            body["deliveryMethod"] = "StorePickup";
            body["pickupPointId"] = pointId;
            body["paymentMethod"] = "PayInStore";
            body["updateProfile"] = true;
        });

        await CreatedAsync(await SubmitAsync(rig, PickingUp("Ana Pérez"), session: session));
        var first = (await BuyerAsync(rig, session))["profile"]!;
        await CreatedAsync(await SubmitAsync(rig, UpdatingProfile(rig), session: session));
        var receipt = await CreatedAsync(await SubmitAsync(rig, PickingUp("Ana Recoge"), session: session));

        // Sin perfil previo no hay envío que conservar.
        Assert.Null(first["shipping"]);
        Assert.True((bool)first["shippingSameAsBilling"]!);
        Assert.False((bool)receipt["buyerSessionRejected"]!);
        var profile = (await BuyerAsync(rig, session))["profile"]!;
        Assert.Equal("Ana Recoge", (string)profile["billing"]!["name"]!);
        Assert.False((bool)profile["shippingSameAsBilling"]!);
        Assert.Equal("Luis Gómez", (string?)profile["shipping"]?["recipientName"]);
        Assert.Equal("Carrera 9 # 8-7", (string?)profile["shipping"]?["address"]);
    }

    [Fact]
    public async Task UpdateProfileReplacesItWithASpanishNie()
    {
        await using var rig = await OpenRigAsync(salesCountries: ["CO", "ES"]);
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);

        var receipt = await CreatedAsync(await SubmitAsync(rig, WithSpanishNie(rig, UpdatingProfile(rig)), session: session));

        Assert.False((bool)receipt["buyerSessionRejected"]!);
        var profile = (await BuyerAsync(rig, session))["profile"]!;
        Assert.Equal("NIE", (string)profile["billing"]!["identificationType"]!);
        Assert.Equal("ES", (string)profile["billing"]!["country"]!);
    }

    [Fact]
    public async Task UpdateProfileWithASessionFromAnotherHostIsIgnoredAndFlagged()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        await LoginAsync(rig);
        // Una sesión válida de la misma cuenta, emitida en otra tienda.
        var accountId = Guid.Parse((await rig.ScalarTextAsync("SELECT id FROM buyers.accounts"))!);
        string foreignSession;
        await using (var scope = rig.Fixture.Settings.Factory.Services.CreateAsyncScope())
        {
            (foreignSession, _) = await scope.ServiceProvider.GetRequiredService<BuyerSessions>()
                .IssueAsync(accountId, "otra-tienda.lulocrm.com", "203.0.113.5", TestContext.Current.CancellationToken);
        }

        var receipt = await CreatedAsync(await SubmitAsync(rig, UpdatingProfile(rig), session: foreignSession));

        Assert.True((bool)receipt["buyerSessionRejected"]!);
        Assert.Equal(0, await rig.CountAsync("SELECT count(*) FROM buyers.profiles"));
        Assert.Equal(1, await rig.CountAsync("SELECT count(*) FROM quotations.orders"));
    }

    [Fact]
    public async Task UpdateProfileWithoutTheHeaderIsFlagged()
    {
        await using var rig = await OpenRigAsync();

        var receipt = await CreatedAsync(await SubmitAsync(rig, UpdatingProfile(rig)));

        Assert.True((bool)receipt["buyerSessionRejected"]!);
        Assert.Equal(1, await rig.CountAsync("SELECT count(*) FROM quotations.orders"));
    }

    // ---- La cuenta en el pedido (pedidos del comprador §4.2) ----------------------------------------------------------------

    // ScalarTextAsync devuelve "" para un NULL de SQL (DBNull.ToString()).
    internal static async Task<string?> OrderBuyerAccountAsync(Rig rig, Guid orderId) =>
        await rig.ScalarTextAsync($"SELECT buyer_account_id::text FROM quotations.orders WHERE id = '{orderId}'") is { Length: > 0 } id
            ? id
            : null;

    private static async Task<JsonNode> BuyerOrdersAsync(Rig rig, string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/buyer/orders"));
        request.Headers.Add("X-Qep-Visitor-Ip", NextIp());
        request.Headers.Add("X-Qep-Buyer-Session", session);
        var response = await rig.Fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        var json = await JsonAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, json.ToJsonString());
        return json;
    }

    internal static async Task<string> AccountIdAsync(Rig rig, string email) =>
        (await rig.ScalarTextAsync($"SELECT id::text FROM buyers.accounts WHERE email = '{email}'"))!;

    [Fact]
    public async Task ACheckoutWithAValidSessionStampsTheAccountWithoutUpdateProfile()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig), session: session));

        var orderId = (Guid)receipt["id"]!;
        Assert.False((bool)receipt["buyerSessionRejected"]!);
        Assert.Equal(await AccountIdAsync(rig, "ana@test.co"), await OrderBuyerAccountAsync(rig, orderId));
        var listed = await BuyerOrdersAsync(rig, session);
        Assert.Equal([orderId], listed["items"]!.AsArray().Select(item => (Guid)item!["id"]!));
    }

    [Fact]
    public async Task ACheckoutWithASessionFromAnotherStoreIsAGuestOrder()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);
        var accountId = Guid.Parse(await AccountIdAsync(rig, "ana@test.co"));
        string foreignSession;
        await using (var scope = rig.Fixture.Settings.Factory.Services.CreateAsyncScope())
        {
            (foreignSession, _) = await scope.ServiceProvider.GetRequiredService<BuyerSessions>()
                .IssueAsync(accountId, "otra-tienda.lulocrm.com", "203.0.113.5", TestContext.Current.CancellationToken);
        }

        // Un correo de facturación sin cuenta: si no, la regla del correo (spec 2026-11-15 §3.1) enlazaría los dos pedidos.
        var guestBody = Body(rig, body => body["billing"] = Billing(rig, "sin-cuenta@test.co"));
        var foreign = await CreatedAsync(await SubmitAsync(rig, guestBody, session: foreignSession));
        var anonymous = await CreatedAsync(await SubmitAsync(rig, Body(rig, body => body["billing"] = Billing(rig, "sin-cuenta@test.co"))));

        // Sin updateProfile la sesión que no sirve no marca el recibo: el pedido sale como invitado y nada más.
        Assert.False((bool)foreign["buyerSessionRejected"]!);
        Assert.Null(await OrderBuyerAccountAsync(rig, (Guid)foreign["id"]!));
        Assert.Null(await OrderBuyerAccountAsync(rig, (Guid)anonymous["id"]!));
        Assert.Empty((await BuyerOrdersAsync(rig, session))["items"]!.AsArray());
    }

    [Fact]
    public async Task ADeferredSignupLinksTheOrderToTheNewAccount()
    {
        await using var rig = await OpenRigAsync();

        var receipt = await CreatedAsync(await SubmitAsync(rig, WithAccount(rig)));
        var orderId = (Guid)receipt["id"]!;
        Assert.Null(await OrderBuyerAccountAsync(rig, orderId));
        await rig.DrainBuyerSignupsAsync();

        Assert.Equal(await AccountIdAsync(rig, "ana@test.co"), await OrderBuyerAccountAsync(rig, orderId));
        var token = (await rig.OutboxAsync(BuyerIntegrationEvents.EmailVerificationRequested))
            .Select(payload => JsonNode.Parse(payload)!)
            .Last(payload => (string?)payload["email"] == "ana@test.co")["token"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, (await rig.PostBuyerAsync("/email/verify", new { token, password = Password })).StatusCode);
        var session = await LoginAsync(rig, password: Password);
        var listed = await BuyerOrdersAsync(rig, session);
        Assert.Equal([orderId], listed["items"]!.AsArray().Select(item => (Guid)item!["id"]!));
    }

    // Spec 2026-11-15 §3.1, caso PED-2026-0005: «crear cuenta» con una cuenta ya verificada enlaza el pedido en el checkout, y el
    // alta sigue mandando el aviso «ya tienes cuenta». Reemplaza la regla anterior, que lo dejaba sin cuenta.
    [Fact]
    public async Task CreateAccountWithAnAlreadyVerifiedEmailLinksTheOrder()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");

        var receipt = await CreatedAsync(await SubmitAsync(rig, WithAccount(rig)));
        await rig.DrainBuyerSignupsAsync();

        Assert.Single(await rig.OutboxAsync(BuyerIntegrationEvents.ExistingAccountNotice));
        Assert.Equal(await AccountIdAsync(rig, "ana@test.co"), await OrderBuyerAccountAsync(rig, (Guid)receipt["id"]!));
    }

    [Fact]
    public async Task GuestCheckoutWithTheEmailOfAVerifiedAccountLinksTheOrder()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        Assert.Equal(await AccountIdAsync(rig, "ana@test.co"), await OrderBuyerAccountAsync(rig, (Guid)receipt["id"]!));
    }

    [Fact]
    public async Task GuestCheckoutWithTheEmailOfAnUnverifiedAccountLeavesItUnlinked()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterAsync("ana@test.co");

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig)));

        Assert.Null(await OrderBuyerAccountAsync(rig, (Guid)receipt["id"]!));
    }

    [Fact]
    public async Task CheckoutWithASessionKeepsTheSessionAccountOverTheBillingEmail()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        await rig.RegisterVerifiedAsync("luis@test.co");
        var session = await LoginAsync(rig, email: "luis@test.co");

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig), session: session));

        Assert.Equal(await AccountIdAsync(rig, "luis@test.co"), await OrderBuyerAccountAsync(rig, (Guid)receipt["id"]!));
    }

    [Fact]
    public async Task GuestCheckoutMatchesTheEmailIgnoringCaseAndSpaces()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");

        var receipt = await CreatedAsync(await SubmitAsync(rig, Body(rig, body => body["billing"] = Billing(rig, " ANA@test.co "))));

        Assert.Equal(await AccountIdAsync(rig, "ana@test.co"), await OrderBuyerAccountAsync(rig, (Guid)receipt["id"]!));
    }

    [Fact]
    public async Task ARetryWithUpdateProfileReturnsTheFirstReceiptAndDoesNotTouchTheProfile()
    {
        await using var rig = await OpenRigAsync();
        await rig.RegisterVerifiedAsync("ana@test.co");
        var session = await LoginAsync(rig);
        var body = UpdatingProfile(rig);
        await CreatedAsync(await SubmitAsync(rig, body, session: session));
        var savedAt = await rig.ScalarTextAsync("SELECT updated_at::text FROM buyers.profiles");

        // El reintento, ya sin una sesión que sirva: igual devuelve el primer recibo, sin marca y sin tocar el perfil.
        var retry = await CreatedAsync(await SubmitAsync(rig, body, session: "token-que-no-existe"));

        Assert.False((bool)retry["buyerSessionRejected"]!);
        Assert.Equal(savedAt, await rig.ScalarTextAsync("SELECT updated_at::text FROM buyers.profiles"));
    }
}
