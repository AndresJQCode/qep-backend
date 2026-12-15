using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;
using QepApiFactory = Modules.Tenancy.IntegrationTests.TenancyApiFactory;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-11-30: cada card de /settings guarda sola, con su ruta y el etag de su sección
/// (`sectionETags`). Las rutas de hoy (`PUT /settings`, `/settings/logo`) no cambian. El logo por
/// `/identity/logo` se prueba en <see cref="TenantLogoApiTests"/>, que tiene el Storage en memoria.
/// </summary>
public sealed class TenantSettingsSectionsApiTests(SharedTenancyHost host) : IClassFixture<SharedTenancyHost>
{
    // Uno por prueba (xUnit crea una instancia por prueba): las pruebas de la clase comparten el host.
    private readonly string TenantId = Guid.CreateVersion7().ToString();
    private readonly string OtherTenantId = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-000000000002";
    private const string OtherSubjectId = "01900000-0000-7000-8000-0000000000fe";
    private static readonly string[] Sections = ["identity", "regional", "customers", "appearance"];

    private static readonly object RelaxedPolicyBody = new
    {
        document = new { onCustomerSave = false, onBilling = true },
        city = new { onCustomerSave = false, onBilling = false },
    };

    private const string SettingsOutboxCountSql =
        "SELECT count(*)::text FROM platform.outbox_messages WHERE event_name = 'tenancy.tenant-settings-updated.v1'";

    [Fact]
    public async Task GetReturnsTheFourSectionETags()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        var settings = await GetSettingsAsync(client);

        var etags = settings.GetProperty("sectionETags");
        var values = Sections
            .Select(section => etags.GetProperty(section).GetString()!)
            .ToArray();
        Assert.All(values, value => Assert.Matches("^[A-Za-z0-9_-]+$", value));
        Assert.Equal(4, values.Distinct().Count());
        Assert.True(settings.GetProperty("version").GetInt64() > 0);
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("regional")]
    [InlineData("customers")]
    public async Task ASectionWriteWithoutIfMatchIs428(string section)
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        var response = await PutSectionAsync(client, section, ifMatch: null, ValidBody(section));

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal("precondition.if_match_required", await ProblemCodeAsync(response));
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("regional")]
    [InlineData("customers")]
    public async Task ASectionWriteWithAStaleETagIs412(string section)
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var stale = await SectionETagAsync(client, section);
        (await PutSectionAsync(client, section, Quote(stale), ChangedBody(section))).EnsureSuccessStatusCode();

        var response = await PutSectionAsync(client, section, Quote(stale), ValidBody(section));

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("concurrency.conflict", await ProblemCodeAsync(response));
    }

    // El If-Match de las rutas viejas no sirve en las nuevas: la versión no es un etag de sección.
    [Fact]
    public async Task TheAggregateVersionIsNotASectionETag()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var version = (await GetSettingsAsync(client)).GetProperty("version").GetInt64();

        var response = await PutSectionAsync(client, "identity", $"\"{version}\"", new { displayName = "QCode Nuevo" });

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
    }

    [Fact]
    public async Task PutIdentityChangesTheNameAndMovesOnlyTheIdentityETag()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var before = await GetSettingsAsync(client);

        var response = await PutSectionAsync(
            client, "identity", Quote(ETagOf(before, "identity")), new { displayName = "QCode Nuevo" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await ReadJsonAsync(response);
        Assert.Equal("QCode Nuevo", after.GetProperty("displayName").GetString());
        Assert.NotEqual(ETagOf(before, "identity"), ETagOf(after, "identity"));
        Assert.Equal(ETagOf(before, "regional"), ETagOf(after, "regional"));
        Assert.Equal(ETagOf(before, "customers"), ETagOf(after, "customers"));
        // La versión del agregado sigue subiendo: es el If-Match de PUT /settings.
        Assert.True(after.GetProperty("version").GetInt64() > before.GetProperty("version").GetInt64());
        Assert.Equal(ETagOf(after, "identity"), ETagOf(await GetSettingsAsync(client), "identity"));
    }

    // El caso que motiva el cambio: dos administradores en cards distintas no chocan.
    [Fact]
    public async Task AChangeInAnotherSectionDoesNotStaleThisOne()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var loaded = await GetSettingsAsync(client);

        (await PutSectionAsync(client, "regional", Quote(ETagOf(loaded, "regional")), ChangedBody("regional")))
            .EnsureSuccessStatusCode();
        (await PutSectionAsync(client, "customers", Quote(ETagOf(loaded, "customers")), ChangedBody("customers")))
            .EnsureSuccessStatusCode();
        var response = await PutSectionAsync(
            client, "identity", Quote(ETagOf(loaded, "identity")), new { displayName = "QCode Nuevo" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("QCode Nuevo", body.GetProperty("displayName").GetString());
        Assert.Equal("USD", body.GetProperty("defaultCurrency").GetString());
        Assert.Equal("OnCustomerSave", body.GetProperty("personTypeRequirement").GetString());
    }

    // Revisión I-1/M-3: la carrera real. Dos cards distintas guardadas a la vez, cada una con su etag vigente: el
    // token Version de EF frena a la segunda, que se reaplica en vez de responder 412. Varias rondas para que la
    // carrera ocurra de verdad al menos una vez.
    [Fact]
    public async Task TwoSectionsSavedAtTheSameTimeBothSucceed()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        for (var round = 0; round < 5; round++)
        {
            var loaded = await GetSettingsAsync(client);
            var name = $"QCode Ronda {round}";
            var currency = round % 2 == 0 ? "USD" : "COP";

            var responses = await Task.WhenAll(
                PutSectionAsync(client, "identity", Quote(ETagOf(loaded, "identity")), new { displayName = name }),
                PutSectionAsync(
                    client, "regional", Quote(ETagOf(loaded, "regional")), RegionalBody(currency: currency)));

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            var stored = await GetSettingsAsync(client);
            Assert.Equal(name, stored.GetProperty("displayName").GetString());
            Assert.Equal(currency, stored.GetProperty("defaultCurrency").GetString());
        }
    }

    // La misma card con el mismo If-Match, a la vez: una gana y la otra es un 412 legítimo, sea por el etag o
    // por el token de EF seguido del etag que ya cambió.
    [Fact]
    public async Task TwoWritesToTheSameSectionWithTheSameIfMatchOneWins()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var etag = Quote(await SectionETagAsync(client, "identity"));

        var responses = await Task.WhenAll(
            PutSectionAsync(client, "identity", etag, new { displayName = "QCode Primero" }),
            PutSectionAsync(client, "identity", etag, new { displayName = "QCode Segundo" }));

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed],
            responses.Select(response => response.StatusCode).Order());
        var loser = responses.Single(response => response.StatusCode == HttpStatusCode.PreconditionFailed);
        Assert.Equal("concurrency.conflict", await ProblemCodeAsync(loser));
        var winner = await ReadJsonAsync(responses.Single(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(
            winner.GetProperty("displayName").GetString(),
            (await GetSettingsAsync(client)).GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task PutRegionalChangesItsFieldsAndKeepsTheCultureAndTheName()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var before = await GetSettingsAsync(client);

        var response = await PutSectionAsync(
            client,
            "regional",
            Quote(ETagOf(before, "regional")),
            new
            {
                country = "mx",
                timeZone = "America/Mexico_City",
                dateFormat = "dd/MM/yyyy",
                defaultCurrency = "usd",
                numberFormat = "1,234.56",
                language = "es-ES",
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("MX", body.GetProperty("country").GetString());
        Assert.Equal("America/Mexico_City", body.GetProperty("timeZone").GetString());
        Assert.Equal("dd/MM/yyyy", body.GetProperty("dateFormat").GetString());
        Assert.Equal("USD", body.GetProperty("defaultCurrency").GetString());
        Assert.Equal("1,234.56", body.GetProperty("numberFormat").GetString());
        Assert.Equal("es-ES", body.GetProperty("language").GetString());
        Assert.Equal("es-CO", body.GetProperty("defaultCulture").GetString());
        Assert.Equal("QCode Demo", body.GetProperty("displayName").GetString());
        Assert.Equal(ETagOf(before, "identity"), ETagOf(body, "identity"));
        Assert.Equal(ETagOf(before, "customers"), ETagOf(body, "customers"));
    }

    [Fact]
    public async Task PutRegionalWithoutLanguageKeepsTheStoredOne()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var first = await PutSectionAsync(
            client, "regional", Quote(await SectionETagAsync(client, "regional")), RegionalBody(language: "es-ES"));
        first.EnsureSuccessStatusCode();

        var response = await PutSectionAsync(
            client, "regional", Quote(ETagOf(await ReadJsonAsync(first), "regional")), RegionalBody(currency: "USD"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("es-ES", (await ReadJsonAsync(response)).GetProperty("language").GetString());
    }

    [Fact]
    public async Task PutRegionalWithAMissingFieldIs422WithTheErrorsMap()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        var response = await PutSectionAsync(
            client,
            "regional",
            Quote(await SectionETagAsync(client, "regional")),
            new { country = "CO", timeZone = "America/Bogota", dateFormat = "yyyy-MM-dd", numberFormat = "1.234,56" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await ReadJsonAsync(response);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.Contains(
            problem.GetProperty("errors").EnumerateObject(),
            error => error.Name.Equals("defaultCurrency", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("country", "C1", "tenancy.settings.country.invalid")]
    [InlineData("timeZone", "Mars/Olympus", "tenancy.settings.time_zone.invalid")]
    [InlineData("dateFormat", "yyyy/MM/dd", "tenancy.settings.date_format.invalid")]
    [InlineData("defaultCurrency", "XYZ", "tenancy.settings.default_currency.invalid")]
    [InlineData("numberFormat", "1 234,56", "tenancy.settings.number_format.invalid")]
    [InlineData("language", "es-CO", "tenancy.settings.language.invalid")]
    public async Task PutRegionalAnswersEachDomainCode(string field, string value, string code)
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var body = new Dictionary<string, string>
        {
            ["country"] = "CO",
            ["timeZone"] = "America/Bogota",
            ["dateFormat"] = "yyyy-MM-dd",
            ["defaultCurrency"] = "COP",
            ["numberFormat"] = "1.234,56",
            [field] = value,
        };

        var response = await PutSectionAsync(client, "regional", Quote(await SectionETagAsync(client, "regional")), body);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task PutIdentityWithAnInvalidNameIsTheDomainCode()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        var response = await PutSectionAsync(
            client, "identity", Quote(await SectionETagAsync(client, "identity")), new { displayName = "Q" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("tenancy.settings.display_name.invalid", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task PutCustomersChangesTheRequirementAndThePolicy()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var before = await GetSettingsAsync(client);

        var response = await PutSectionAsync(
            client,
            "customers",
            Quote(ETagOf(before, "customers")),
            new { personTypeRequirement = "OnCustomerSave", customerFieldPolicy = RelaxedPolicyBody });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("OnCustomerSave", body.GetProperty("personTypeRequirement").GetString());
        var policy = body.GetProperty("customerFieldPolicy");
        Assert.False(policy.GetProperty("document").GetProperty("onCustomerSave").GetBoolean());
        Assert.True(policy.GetProperty("document").GetProperty("onBilling").GetBoolean());
        Assert.False(policy.GetProperty("city").GetProperty("onBilling").GetBoolean());
        Assert.Equal(ETagOf(before, "identity"), ETagOf(body, "identity"));
        Assert.Equal(ETagOf(before, "regional"), ETagOf(body, "regional"));
    }

    [Fact]
    public async Task PutCustomersWithoutKeysKeepsWhatIsStoredAndTheETags()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var first = await PutSectionAsync(
            client, "customers", Quote(await SectionETagAsync(client, "customers")), ChangedBody("customers"));
        first.EnsureSuccessStatusCode();
        var stored = await ReadJsonAsync(first);

        var response = await PutSectionAsync(client, "customers", Quote(ETagOf(stored, "customers")), new { });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("OnCustomerSave", body.GetProperty("personTypeRequirement").GetString());
        Assert.False(body.GetProperty("customerFieldPolicy").GetProperty("city").GetProperty("onBilling").GetBoolean());
        Assert.Equal(stored.GetProperty("sectionETags").ToString(), body.GetProperty("sectionETags").ToString());
    }

    [Fact]
    public async Task PutCustomersWithAnInconsistentPolicyIsTheDomainCode()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        var response = await PutSectionAsync(
            client,
            "customers",
            Quote(await SectionETagAsync(client, "customers")),
            new
            {
                customerFieldPolicy = new
                {
                    document = new { onCustomerSave = true, onBilling = true },
                    city = new { onCustomerSave = true, onBilling = false },
                },
            });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("tenancy.settings.customer_field_policy.invalid", await ProblemCodeAsync(response));
    }

    // Un PUT que no cambia nada responde 200 con los mismos etags, y no escribe evento.
    [Fact]
    public async Task APutWithoutChangesKeepsTheETagsAndWritesNoEvent()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var before = await GetSettingsAsync(client);
        await using var connection = new NpgsqlConnection(lease.Database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var outboxBefore = await QueryRowAsync(connection, SettingsOutboxCountSql);

        var response = await PutSectionAsync(
            client, "identity", Quote(ETagOf(before, "identity")), new { displayName = "QCode Demo" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(before.GetProperty("sectionETags").ToString(), body.GetProperty("sectionETags").ToString());
        Assert.Equal(before.GetProperty("version").GetInt64(), body.GetProperty("version").GetInt64());
        Assert.Equal(outboxBefore![0], (await QueryRowAsync(connection, SettingsOutboxCountSql))![0]);
    }

    [Fact]
    public async Task PutRegionalAuditsAndPublishesOnlyTheRegionalFields()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        var response = await PutSectionAsync(
            client, "regional", Quote(await SectionETagAsync(client, "regional")), RegionalBody(currency: "USD"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var connection = new NpgsqlConnection(lease.Database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var audit = await QueryRowAsync(
            connection,
            """
            SELECT actor_id::text, changed_fields::text
            FROM audit.entries
            WHERE tenant_id = @tenantId AND action = 'tenancy.settings.updated'
            ORDER BY occurred_at DESC
            LIMIT 1
            """,
            TenantId);
        Assert.NotNull(audit);
        Assert.Equal(SubjectId, audit![0]);
        Assert.Contains("defaultCurrency", audit[1], StringComparison.Ordinal);
        Assert.DoesNotContain("displayName", audit[1], StringComparison.Ordinal);
        Assert.DoesNotContain("defaultCulture", audit[1], StringComparison.Ordinal);

        var outbox = await QueryRowAsync(
            connection,
            """
            SELECT correlation_id, payload::text
            FROM platform.outbox_messages
            WHERE event_name = 'tenancy.tenant-settings-updated.v1' AND payload::text ILIKE '%' || @tenantId::text || '%'
            ORDER BY occurred_at DESC
            LIMIT 1
            """,
            TenantId);
        Assert.NotNull(outbox);
        Assert.False(string.IsNullOrWhiteSpace(outbox![0]));
        Assert.Contains("defaultCurrency", outbox[1], StringComparison.Ordinal);
        Assert.DoesNotContain("displayName", outbox[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("regional")]
    [InlineData("customers")]
    public async Task AnotherTenantCannotWriteASection(string section)
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        string etag;
        using (var owner = CreateClient(factory))
        {
            etag = await SectionETagAsync(owner, section);
        }

        using var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", OtherSubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", OtherTenantId);

        var response = await PutSectionAsync(client, section, Quote(etag), ValidBody(section));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AMemberWithoutUpdateCannotWriteASection()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Add("X-Permissions", "tenancy.settings.read");
        var etag = await SectionETagAsync(client, "identity");

        var response = await PutSectionAsync(client, "identity", Quote(etag), new { displayName = "QCode Nuevo" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // La ventana de despliegue: el frontend desplegado sigue usando PUT /settings con la versión.
    [Fact]
    public async Task TheLegacyPutStillTakesTheVersionAndMovesTheSectionETags()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var get = await client.GetAsync($"/api/v1/tenants/{TenantId}/settings", TestContext.Current.CancellationToken);
        var before = await ReadJsonAsync(get);

        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{TenantId}/settings")
        {
            Content = JsonContent.Create(new
            {
                displayName = "QCode Nuevo",
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
                defaultCurrency = "COP",
                numberFormat = "1.234,56",
                country = "CO",
            }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", get.Headers.ETag!.Tag);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await ReadJsonAsync(response);
        Assert.Equal($"\"{after.GetProperty("version").GetInt64()}\"", response.Headers.ETag!.Tag);
        Assert.NotEqual(ETagOf(before, "identity"), ETagOf(after, "identity"));
        Assert.Equal(ETagOf(before, "regional"), ETagOf(after, "regional"));
    }

    // Spec 2026-12-12: la card «Apariencia» (Colores de la empresa). Cada prueba deja su evidencia.
    [Fact]
    public async Task AppearanceOfATenantThatNeverConfiguredIsNull()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/settings");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_get_tenant_sin_configurar_devuelve_null.json", request, null, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        AssertColors(body, brandColor: null, actionColor: null);
        Assert.Matches("^[A-Za-z0-9_-]+$", ETagOf(body, "appearance"));
    }

    [Fact]
    public async Task PutAppearanceWithTwoValidColorsSavesThem()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var before = await GetSettingsAsync(client);
        var body = new { brandColor = "#1a7f5a", actionColor = "#FF6600" };
        using var request = AppearanceRequest(Quote(ETagOf(before, "appearance")), body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_put_colores_validos_devuelve_200.json", request, body, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await ReadJsonAsync(response);
        AssertColors(after, "#1A7F5A", "#FF6600");
        Assert.NotEqual(ETagOf(before, "appearance"), ETagOf(after, "appearance"));
        Assert.Equal(ETagOf(before, "identity"), ETagOf(after, "identity"));
        Assert.Equal(ETagOf(before, "regional"), ETagOf(after, "regional"));
        Assert.Equal(ETagOf(before, "customers"), ETagOf(after, "customers"));
    }

    [Fact]
    public async Task GetAfterPuttingAppearanceReturnsTheColors()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var saved = await SaveColorsAsync(client, "#1A7F5A", "#FF6600");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{TenantId}/settings");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_get_devuelve_colores_guardados.json", request, null, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        AssertColors(body, "#1A7F5A", "#FF6600");
        Assert.Equal(ETagOf(saved, "appearance"), ETagOf(body, "appearance"));
    }

    [Fact]
    public async Task PutAppearanceWithBothNullClearsTheColors()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var saved = await SaveColorsAsync(client, "#1A7F5A", "#FF6600");
        var body = new { brandColor = (string?)null, actionColor = (string?)null };
        using var request = AppearanceRequest(Quote(ETagOf(saved, "appearance")), body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_put_dos_null_devuelve_200.json", request, body, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertColors(await GetSettingsAsync(client), brandColor: null, actionColor: null);
    }

    [Fact]
    public async Task PutAppearanceWithAnInvalidBrandColorIs422()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var body = new { brandColor = "rojo", actionColor = "#FF6600" };
        using var request = AppearanceRequest(Quote(await SectionETagAsync(client, "appearance")), body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_put_brand_color_invalido_devuelve_422.json", request, body, response);
        await AssertFieldProblemAsync(response, "tenancy.appearance.brand_color_invalid", "brandColor");
    }

    [Fact]
    public async Task PutAppearanceWithAnInvalidActionColorIs422()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var body = new { brandColor = "#1A7F5A", actionColor = "#FF66" };
        using var request = AppearanceRequest(Quote(await SectionETagAsync(client, "appearance")), body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_put_action_color_invalido_devuelve_422.json", request, body, response);
        await AssertFieldProblemAsync(response, "tenancy.appearance.action_color_invalid", "actionColor");
    }

    [Fact]
    public async Task PutAppearanceWithOnlyOneColorIs422()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var body = new { brandColor = "#1A7F5A", actionColor = (string?)null };
        using var request = AppearanceRequest(Quote(await SectionETagAsync(client, "appearance")), body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_put_colores_incompletos_devuelve_422.json", request, body, response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("tenancy.appearance.colors_incomplete", await ProblemCodeAsync(response));
        AssertColors(await GetSettingsAsync(client), brandColor: null, actionColor: null);
    }

    [Fact]
    public async Task PutAppearanceWithAStaleETagIs412()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var stale = await SectionETagAsync(client, "appearance");
        await SaveColorsAsync(client, "#1A7F5A", "#FF6600");
        var body = new { brandColor = "#000000", actionColor = "#FFFFFF" };
        using var request = AppearanceRequest(Quote(stale), body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_put_etag_viejo_devuelve_412.json", request, body, response);
        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("concurrency.conflict", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task PutAppearanceWithoutIfMatchIs428()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var body = new { brandColor = "#1A7F5A", actionColor = "#FF6600" };
        using var request = AppearanceRequest(ifMatch: null, body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_put_sin_if_match_devuelve_428.json", request, body, response);
        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal("precondition.if_match_required", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task PutAppearanceWithoutUpdatePermissionIs403()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        client.DefaultRequestHeaders.Add("X-Permissions", "tenancy.settings.read");
        var body = new { brandColor = "#1A7F5A", actionColor = "#FF6600" };
        using var request = AppearanceRequest(Quote(await SectionETagAsync(client, "appearance")), body);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Appearance_put_sin_permiso_devuelve_403.json", request, body, response);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AChangeInAnotherSectionDoesNotStaleAppearance()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        var loaded = await GetSettingsAsync(client);
        (await PutSectionAsync(client, "regional", Quote(ETagOf(loaded, "regional")), ChangedBody("regional")))
            .EnsureSuccessStatusCode();

        var response = await PutSectionAsync(
            client, "appearance", Quote(ETagOf(loaded, "appearance")),
            new { brandColor = "#1A7F5A", actionColor = "#FF6600" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertColors(await ReadJsonAsync(response), "#1A7F5A", "#FF6600");
    }

    [Fact]
    public async Task PutAppearanceAuditsAndPublishesOnlyTheColors()
    {
        await using var lease = await RentAsync();
        var factory = lease.Factory;
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);

        await SaveColorsAsync(client, "#1A7F5A", "#FF6600");

        await using var connection = new NpgsqlConnection(lease.Database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var audit = await QueryRowAsync(
            connection,
            """
            SELECT changed_fields::text
            FROM audit.entries
            WHERE tenant_id = @tenantId AND action = 'tenancy.settings.updated'
            ORDER BY occurred_at DESC
            LIMIT 1
            """,
            TenantId);
        Assert.NotNull(audit);
        Assert.Contains("brandColor", audit![0], StringComparison.Ordinal);
        Assert.DoesNotContain("displayName", audit[0], StringComparison.Ordinal);

        var outbox = await QueryRowAsync(
            connection,
            """
            SELECT payload::text
            FROM platform.outbox_messages
            WHERE event_name = 'tenancy.tenant-settings-updated.v1' AND payload::text ILIKE '%' || @tenantId::text || '%'
            ORDER BY occurred_at DESC
            LIMIT 1
            """,
            TenantId);
        Assert.NotNull(outbox);
        Assert.Contains("brandColor", outbox![0], StringComparison.Ordinal);
        Assert.DoesNotContain("displayName", outbox[0], StringComparison.Ordinal);
    }

    private static object ValidBody(string section) => section switch
    {
        "identity" => new { displayName = "QCode Demo" },
        "regional" => RegionalBody(),
        _ => new { },
    };

    private static object ChangedBody(string section) => section switch
    {
        "identity" => new { displayName = "QCode Cambiado" },
        "regional" => RegionalBody(currency: "USD"),
        _ => new { personTypeRequirement = "OnCustomerSave", customerFieldPolicy = RelaxedPolicyBody },
    };

    private static object RegionalBody(string currency = "COP", string? language = null) =>
        new
        {
            country = "CO",
            timeZone = "America/Bogota",
            dateFormat = "yyyy-MM-dd",
            defaultCurrency = currency,
            numberFormat = "1.234,56",
            language,
        };

    // Spec 2026-12-12 (rebanada 2): los colores llegan a /auth/preferences por el puerto de lectura, sin tenancy.settings.read.
    [Fact]
    public async Task TheRegionalSettingsCarryTheCompanyColors()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory);
        await SaveColorsAsync(client, "#1A7F5A", "#FF6600");

        var regional = await RegionalSettingsAsync(factory);

        Assert.Equal(new CompanyColors("#1A7F5A", "#FF6600"), regional.CompanyColors);
    }

    [Fact]
    public async Task TheRegionalSettingsOfATenantWithoutColorsHaveNone()
    {
        var factory = host.Factory();
        await SeedTenantAsync(factory);

        var regional = await RegionalSettingsAsync(factory);

        Assert.Null(regional.CompanyColors);
    }

    private async Task<Modules.Tenancy.Application.TenantRegionalSettings> RegionalSettingsAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<Modules.Tenancy.Application.ITenantDirectory>();
        var regional = await directory.GetRegionalSettingsAsync(
            new Modules.Tenancy.Domain.TenantId(Guid.Parse(TenantId)), TestContext.Current.CancellationToken);
        return regional!;
    }

    private HttpRequestMessage AppearanceRequest(string? ifMatch, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{TenantId}/settings/appearance")
        {
            Content = JsonContent.Create(body),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return request;
    }

    /// <summary>Guarda los colores con el etag vigente y devuelve los ajustes que respondió el PUT.</summary>
    private async Task<JsonElement> SaveColorsAsync(HttpClient client, string brandColor, string actionColor)
    {
        var response = await PutSectionAsync(
            client, "appearance", Quote(await SectionETagAsync(client, "appearance")), new { brandColor, actionColor });
        response.EnsureSuccessStatusCode();
        return await ReadJsonAsync(response);
    }

    private static void AssertColors(JsonElement settings, string? brandColor, string? actionColor)
    {
        var appearance = settings.GetProperty("appearance");
        Assert.Equal(brandColor, appearance.GetProperty("brandColor").GetString());
        Assert.Equal(actionColor, appearance.GetProperty("actionColor").GetString());
    }

    private static async Task AssertFieldProblemAsync(HttpResponseMessage response, string code, string field)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await ReadJsonAsync(response);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    private static string Quote(string etag) => $"\"{etag}\"";

    private static string ETagOf(JsonElement settings, string section) =>
        settings.GetProperty("sectionETags").GetProperty(section).GetString()!;

    private async Task<string> SectionETagAsync(HttpClient client, string section) =>
        ETagOf(await GetSettingsAsync(client), section);

    private async Task<HttpResponseMessage> PutSectionAsync(
        HttpClient client, string section, string? ifMatch, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/tenants/{TenantId}/settings/{section}")
        {
            Content = JsonContent.Create(body),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response) =>
        (await ReadJsonAsync(response)).GetProperty("code").GetString();

    private async Task SeedTenantAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        // Nombre completo del struct: el campo `TenantId` de esta clase tapa el tipo.
        dbContext.Tenants.Add(Tenant.Create(
            new Modules.Tenancy.Domain.TenantId(Guid.Parse(TenantId)),
            $"t-{Guid.NewGuid():N}",
            "QCode Demo",
            "es-CO",
            "America/Bogota",
            "yyyy-MM-dd",
            MembershipId.New(),
            DateTimeOffset.UtcNow));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private HttpClient CreateClient(QepApiFactory factory)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantId);
        return client;
    }

    private async Task<JsonElement> GetSettingsAsync(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/tenants/{TenantId}/settings", TestContext.Current.CancellationToken);

    private static async Task<string[]?> QueryRowAsync(
        NpgsqlConnection connection,
        string sql,
        string? tenantId = null)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        if (tenantId is not null)
        {
            command.Parameters.AddWithValue("tenantId", Guid.Parse(tenantId));
        }

        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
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
}
