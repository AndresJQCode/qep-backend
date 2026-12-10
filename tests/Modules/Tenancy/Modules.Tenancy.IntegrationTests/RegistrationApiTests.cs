using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Npgsql;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

public sealed class RegistrationApiTests
{
    [Fact]
    public async Task PolicyEndpointReflectsTheFlag()
    {
        await using var database = await StartDatabaseAsync();

        using (var disabled = new QepApiFactory(database.GetConnectionString(), false))
        using (var client = disabled.CreateClient())
        {
            var policy = await client.GetFromJsonAsync<PolicyPayload>(
                "/api/v1/auth/registration-policy",
                TestContext.Current.CancellationToken);
            Assert.False(policy!.PublicTenantSignupEnabled);
        }

        using (var enabled = new QepApiFactory(database.GetConnectionString(), true))
        using (var client = enabled.CreateClient())
        {
            var policy = await client.GetFromJsonAsync<PolicyPayload>(
                "/api/v1/auth/registration-policy",
                TestContext.Current.CancellationToken);
            Assert.True(policy!.PublicTenantSignupEnabled);
        }
    }

    [Fact]
    public async Task RegisterTenantIsForbiddenWhenSignupDisabled()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), false);
        using var client = CreateOwnerClient(factory, NewEmail());

        var response = await RegisterAsync(client, NewSlug());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task RegisterTenantCreatesActiveTenantAndOwnerMembership()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        var email = NewEmail();
        using var client = CreateOwnerClient(factory, email);

        var response = await RegisterAsync(client, NewSlug());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var registered = await response.Content.ReadFromJsonAsync<RegisterPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        Assert.NotEqual(Guid.Empty, registered!.TenantId);
        Assert.NotEqual(Guid.Empty, registered.OwnerUserId);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var tenant = await QueryRowAsync(
            connection,
            "SELECT status FROM tenancy.tenants WHERE id = @id",
            ("id", registered.TenantId));
        Assert.Equal("Active", tenant![0]);

        var owner = await QueryRowAsync(
            connection,
            "SELECT status FROM identity.users WHERE email = @email",
            ("email", email));
        Assert.Equal("Active", owner![0]);

        var membership = await QueryRowAsync(
            connection,
            """
            SELECT state FROM tenancy.memberships
            WHERE tenant_id = @tenantId AND user_id = @userId
            """,
            ("tenantId", registered.TenantId),
            ("userId", registered.OwnerUserId));
        Assert.Equal("Active", membership![0]);
    }

    [Fact]
    public async Task RegisterWithOnlyNameAndSlugAppliesTheRegionalDefaults()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        using var client = CreateOwnerClient(factory, NewEmail());

        var created = await client.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new { displayName = "Minimal Org", slug = NewSlug() },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var registered = await created.Content.ReadFromJsonAsync<RegisterPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        using var reader = factory.CreateClient();
        reader.DefaultRequestHeaders.Add("X-Subject-Id", registered!.OwnerUserId.ToString());
        reader.DefaultRequestHeaders.Add("X-Tenant-Id", registered.TenantId.ToString());
        var settings = await reader.GetFromJsonAsync<JsonElement>(
            $"/api/v1/tenants/{registered.TenantId}/settings",
            TestContext.Current.CancellationToken);
        Assert.Equal("es-CO", settings.GetProperty("defaultCulture").GetString());
        Assert.Equal("America/Bogota", settings.GetProperty("timeZone").GetString());
        Assert.Equal("dd/MM/yyyy", settings.GetProperty("dateFormat").GetString());
        Assert.Equal("COP", settings.GetProperty("defaultCurrency").GetString());
        Assert.Equal("1.234,56", settings.GetProperty("numberFormat").GetString());
    }

    // Spec 2026-11-22 (i18n): sin idioma el tenant nuevo habla es-419; con él, el elegido.
    [Theory]
    [InlineData(null, "es-419")]
    [InlineData("es-ES", "es-ES")]
    public async Task RegisterTakesTheLanguageOrDefaultsToLatinAmerica(string? language, string expected)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        using var client = CreateOwnerClient(factory, NewEmail());

        var created = await client.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new { displayName = "Language Org", slug = NewSlug(), language },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var registered = await created.Content.ReadFromJsonAsync<RegisterPayload>(
            TestContext.Current.CancellationToken);
        using var reader = factory.CreateClient();
        reader.DefaultRequestHeaders.Add("X-Subject-Id", registered!.OwnerUserId.ToString());
        reader.DefaultRequestHeaders.Add("X-Tenant-Id", registered.TenantId.ToString());
        var settings = await reader.GetFromJsonAsync<JsonElement>(
            $"/api/v1/tenants/{registered.TenantId}/settings",
            TestContext.Current.CancellationToken);
        Assert.Equal(expected, settings.GetProperty("language").GetString());
    }

    [Fact]
    public async Task RegisterWithAnUnsupportedLanguageIsA422WithTheDomainCode()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        using var client = CreateOwnerClient(factory, NewEmail());

        var created = await client.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new { displayName = "Language Org", slug = NewSlug(), language = "es-CO" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, created.StatusCode);
        var problem = await created.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("tenancy.settings.language.invalid", problem.GetProperty("code").GetString());
    }

    /// <summary>
    /// SDD-CT-06. tenants.slug es único (IX_tenants_slug), y elegir un nombre que alguien ya
    /// tomó es el error más probable en la pantalla de registro. Antes de esta prueba la
    /// violación de unicidad llegaba al handler como una DbUpdateException cruda y volvía como
    /// 500 server.unexpected, así que un error normal de usuario parecía el servidor cayéndose.
    /// </summary>
    [Fact]
    public async Task RegisterTenantRejectsASlugAlreadyTaken()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        var slug = NewSlug();

        using (var firstOwner = CreateOwnerClient(factory, NewEmail()))
        {
            var created = await RegisterAsync(firstOwner, slug);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        // Otra persona, el mismo slug: la colisión es sobre el tenant, no sobre la
        // membresía, así que esto aísla el índice bajo prueba.
        using var secondOwner = CreateOwnerClient(factory, NewEmail());
        var response = await RegisterAsync(secondOwner, slug);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(
            TestContext.Current.CancellationToken);
        Assert.Equal("tenancy.slug.taken", problem!.Code);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var count = await QueryRowAsync(
            connection,
            "SELECT count(*) FROM tenancy.tenants WHERE slug = @slug",
            ("slug", slug));
        Assert.Equal("1", count![0]);
    }

    /// <summary>
    /// Los slugs reservados son las rutas fijas del host del formulario de Soporte (§9.2): un
    /// tenant llamado <c>api</c> taparía una ruta del host.
    /// </summary>
    [Fact]
    public async Task RegisterTenantRejectsAReservedSlug()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        using var owner = CreateOwnerClient(factory, NewEmail());

        var response = await RegisterAsync(owner, "api");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(
            TestContext.Current.CancellationToken);
        Assert.Equal("tenancy.slug.reserved", problem!.Code);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var count = await QueryRowAsync(
            connection,
            "SELECT count(*) FROM tenancy.tenants WHERE slug = @slug",
            ("slug", "api"));
        Assert.Equal("0", count![0]);
    }

    // Spec 2026-12-08: sin slug se genera del nombre, y el nombre de la persona queda en su membresía.
    [Fact]
    public async Task RegisterWithoutSlugGeneratesItFromTheNameAndStoresTheOwnerName()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        using var firstOwner = CreateOwnerClient(factory, NewEmail());
        using var secondOwner = CreateOwnerClient(factory, NewEmail());

        var first = await firstOwner.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new { displayName = "Ferretería Central", ownerName = " Ana Pérez " },
            TestContext.Current.CancellationToken);
        var second = await secondOwner.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new { displayName = "Ferretería Central", slug = "" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var firstTenant = await first.Content.ReadFromJsonAsync<RegisterPayload>(TestContext.Current.CancellationToken);
        var secondTenant = await second.Content.ReadFromJsonAsync<RegisterPayload>(TestContext.Current.CancellationToken);
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        Assert.Equal("ferreteria-central", await SlugOfAsync(connection, firstTenant!.TenantId));
        Assert.Equal("ferreteria-central-2", await SlugOfAsync(connection, secondTenant!.TenantId));
        var owner = await QueryRowAsync(
            connection,
            "SELECT display_name FROM tenancy.memberships WHERE tenant_id = @tenantId AND user_id = @userId",
            ("tenantId", firstTenant.TenantId),
            ("userId", firstTenant.OwnerUserId));
        Assert.Equal("Ana Pérez", owner![0]);
    }

    [Fact]
    public async Task RegisterWithATooLongOwnerNameIs422AndCreatesNoUser()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        var email = NewEmail();
        using var client = CreateOwnerClient(factory, email);

        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/register-tenant",
            new { displayName = "Acme Organization", ownerName = new string('a', 151) },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(TestContext.Current.CancellationToken);
        Assert.Equal("tenancy.membership.display_name_invalid", problem!.Code);
        Assert.Equal("0", await CountUsersAsync(database.GetConnectionString(), email));
    }

    // D-1 del spec 2026-12-08: Google valida antes de aprovisionar, así que un slug tomado no deja un usuario sin membresía.
    [Fact]
    public async Task RegisterWithATakenWrittenSlugCreatesNoUser()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        var slug = NewSlug();
        using var firstOwner = CreateOwnerClient(factory, NewEmail());
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(firstOwner, slug)).StatusCode);
        var email = NewEmail();
        using var secondOwner = CreateOwnerClient(factory, email);

        var response = await RegisterAsync(secondOwner, slug);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("0", await CountUsersAsync(database.GetConnectionString(), email));
    }

    // Spec 2026-12-08: dos altas a la vez reciben la misma sugerencia; la que pierde el índice pide otra.
    [Fact]
    public async Task TwoRegistrationsRacingForTheSameGeneratedSlugBothSucceed()
    {
        var race = new SlugRace();
        await using var database = await StartDatabaseAsync();
        // Host propio: reemplaza las sugerencias.
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        using var raced = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(race.Install));
        using var firstOwner = CreateOwnerClient(raced, NewEmail());
        using var secondOwner = CreateOwnerClient(raced, NewEmail());
        var body = new { displayName = "Carrera Central" };

        var responses = await Task.WhenAll(
            firstOwner.PostAsJsonAsync("/api/v1/auth/register-tenant", body, TestContext.Current.CancellationToken),
            secondOwner.PostAsJsonAsync("/api/v1/auth/register-tenant", body, TestContext.Current.CancellationToken));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var slugs = await QueryRowAsync(
            connection,
            "SELECT string_agg(slug, ',' ORDER BY slug) FROM tenancy.tenants WHERE display_name = @name",
            ("name", body.displayName));
        Assert.Equal("carrera-central,carrera-central-2", slugs![0]);
        Assert.True(race.Calls >= 3, $"Only {race.Calls} suggestions: nobody retried.");
    }

    // Spec 2026-12-08: el doble envío sin slug deja un solo tenant. De la segunda respuesta no se afirma nada: con Google, el
    // aprovisionamiento de un owner ya vinculado falla antes de llegar al tenant (defecto anterior, de Identity).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADoubleSubmitWithoutSlugLeavesOneTenant(bool atOnce)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), true);
        using var client = CreateOwnerClient(factory, NewEmail());
        var body = new { displayName = "Doble Envio" };

        var first = client.PostAsJsonAsync("/api/v1/auth/register-tenant", body, TestContext.Current.CancellationToken);
        if (!atOnce)
        {
            await first;
        }

        var responses = await Task.WhenAll(
            first, client.PostAsJsonAsync("/api/v1/auth/register-tenant", body, TestContext.Current.CancellationToken));

        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Equal("1", await CountTenantsNamedAsync(database.GetConnectionString(), body.displayName));
    }

    private static async Task<string> CountTenantsNamedAsync(string connectionString, string displayName)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return (await QueryRowAsync(
            connection, "SELECT count(*) FROM tenancy.tenants WHERE display_name = @name", ("name", displayName)))![0];
    }

    private static async Task<string> SlugOfAsync(NpgsqlConnection connection, Guid tenantId) =>
        (await QueryRowAsync(connection, "SELECT slug FROM tenancy.tenants WHERE id = @id", ("id", tenantId)))![0];

    private static async Task<string> CountUsersAsync(string connectionString, string email)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return (await QueryRowAsync(connection, "SELECT count(*) FROM identity.users WHERE email = @email", ("email", email)))![0];
    }

    private static string NewEmail() => $"owner-{Guid.NewGuid():N}@example.com";

    private static string NewSlug() => $"org-{Guid.NewGuid():N}"[..12];

    private static async Task<HttpResponseMessage> RegisterAsync(
        HttpClient client,
        string slug)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/auth/register-tenant")
        {
            Content = JsonContent.Create(new
            {
                displayName = "Acme Organization",
                slug,
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            }),
        };
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<string[]?> QueryRowAsync(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(
            TestContext.Current.CancellationToken);
        if (!await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            return null;
        }

        var values = new string[reader.FieldCount];
        for (var index = 0; index < reader.FieldCount; index++)
        {
            values[index] = reader.GetValue(index).ToString() ?? string.Empty;
        }

        return values;
    }

    private static HttpClient CreateOwnerClient(WebApplicationFactory<Program> factory, string email)
    {
        var client = factory.CreateClient();
        // El owner entró con Google (email verificado simulado por el stub de desarrollo).
        client.DefaultRequestHeaders.Add("X-Subject-Id", Guid.CreateVersion7().ToString());
        client.DefaultRequestHeaders.Add("X-Tenant-Id", Guid.CreateVersion7().ToString());
        client.DefaultRequestHeaders.Add("X-Email", email);
        client.DefaultRequestHeaders.Add("X-Email-Verified", "true");
        return client;
    }

    private sealed record PolicyPayload(bool PublicTenantSignupEnabled);

    private sealed record RegisterPayload(Guid TenantId, Guid OwnerUserId);

    /// <summary>Las extensiones de ProblemDetails llegan aplanadas en la raíz (ApiExceptionHandler).</summary>
    private sealed record ProblemPayload(string Code);

    private sealed class QepApiFactory(string connectionString, bool signupEnabled)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fijado, no heredado: appsettings.json lleva el proveedor con el que se despliega el
            // producto, y una suite de integración que depende de eso termina dependiendo de las
            // credenciales de quien la corra. Con "infobip" y las claves de Infobip ausentes —CI,
            // un clon nuevo— NotificationsOptionsValidator falla al arrancar y todas las pruebas
            // del archivo mueren antes de llegar a su aserción.
            // El canal de log es el default de desarrollo (SDD-CT-03). SDD-CT-17.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.UseSetting(
                "Registration:PublicTenantSignupEnabled",
                signupEnabled ? "true" : "false");
        }
    }
}

/// <summary>Las dos primeras sugerencias devuelven la misma, como dos altas que leen antes de que ninguna guarde.</summary>
internal sealed class SlugRace
{
    private int _calls;
    private string? _first;

    public int Calls => Volatile.Read(ref _calls);

    public void Install(IServiceCollection services)
    {
        var original = services.Last(descriptor => descriptor.ServiceType == typeof(ITenantSlugSuggestions));
        services.Remove(original);
        services.AddScoped<ITenantSlugSuggestions>(provider => new Stale(
            (ITenantSlugSuggestions)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!), this));
    }

    private sealed class Stale(ITenantSlugSuggestions inner, SlugRace race) : ITenantSlugSuggestions
    {
        public async Task<string> SuggestAsync(string displayName, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref race._calls);
            var suggested = await inner.SuggestAsync(displayName, cancellationToken);
            return call <= 2 ? Interlocked.CompareExchange(ref race._first, suggested, null) ?? suggested : suggested;
        }
    }
}
