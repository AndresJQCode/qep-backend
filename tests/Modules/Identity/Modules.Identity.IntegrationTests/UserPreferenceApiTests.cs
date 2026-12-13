using Qep.Testing;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Identity.Domain;
using Modules.Identity.Infrastructure.Persistence;
using Modules.Tenancy.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace Modules.Identity.IntegrationTests;

/// <summary>
/// ACC-03. Cubre <c>GET</c>/<c>PUT /api/v1/auth/preferences</c>.
///
/// Lo que más importa acá es <c>CA-ACC-03-04</c>: la preferencia es del usuario **en cada
/// tenant** (SDD-OD-17), así que dos tenants del mismo usuario tienen que quedar aislados.
///
/// El `403` del endpoint **no se prueba acá**: por el camino del stub, un request sin tenant
/// muere en la autenticación con `401` y nunca llega. Ver el comentario de
/// <see cref="WithoutTenantTheStubRejectsBeforeReachingTheEndpoint"/>.
/// </summary>
public sealed class UserPreferenceApiTests
{
    private const string Endpoint = "/api/v1/auth/preferences";
    private const string SubjectId = "01900000-0000-7000-8000-0000000000a1";
    private const string TenantId = "01900000-0000-7000-8000-0000000000b1";
    private const string OtherTenantId = "01900000-0000-7000-8000-0000000000b2";

    private const string BrandColor = "#1A7F5A";
    private const string ActionColor = "#FF6600";
    private const string SettingsEndpoint = $"/api/v1/tenants/{TenantId}/settings";

    private sealed record PreferenceBody(string ColorScheme, string Mode);

    [Fact]
    public async Task GetReturnsTheDefaultForSomeoneWhoNeverChose()
    {
        // CA-ACC-03-01. No tener preferencia es un estado normal, no un 404: así el default
        // no queda duplicado en el cliente. Spec 2026-12-12: ese default es heredar los colores de la empresa.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("Preferences_get_sin_preferencia_devuelve_company.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<PreferenceBody>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("company", body!.ColorScheme);
        Assert.Equal("light", body.Mode);
    }

    // Spec 2026-12-12 (rebanada 2): todo miembro hereda los Colores de la empresa por `companyColors`.
    [Fact]
    public async Task ACompanyWithColorsSendsThemInThePreferences()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        await SaveCompanyColorsAsync(client, BrandColor, ActionColor);

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync(
            "Preferences_get_empresa_con_colores_devuelve_companyColors.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertCompanyColors(await ReadJsonAsync(response), BrandColor, ActionColor);
    }

    [Fact]
    public async Task ACompanyWithoutColorsSendsNull()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("Preferences_get_empresa_sin_colores_devuelve_null.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("companyColors").ValueKind);
    }

    // Un cajero no tiene tenancy.settings.read: por eso los colores viajan por acá y no por /settings.
    [Fact]
    public async Task AMemberWithoutSettingsReadAlsoGetsTheCompanyColors()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var owner = CreateClient(factory, SubjectId, TenantId);
        await SaveCompanyColorsAsync(owner, BrandColor, ActionColor);
        using var cashier = CreateClient(factory, SubjectId, TenantId);
        cashier.DefaultRequestHeaders.Add("X-Permissions", "pos.sale.read,pos.sale.create");

        var settings = await cashier.GetAsync(SettingsEndpoint, TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        var response = await cashier.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync(
            "Preferences_get_cajero_sin_settings_read_recibe_companyColors.json", request, null, response);

        Assert.Equal(HttpStatusCode.Forbidden, settings.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertCompanyColors(await ReadJsonAsync(response), BrandColor, ActionColor);
    }

    [Fact]
    public async Task PutWithCompanySavesItAndReturnsTheCompanyColors()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        await SaveCompanyColorsAsync(client, BrandColor, ActionColor);
        (await client.PutAsJsonAsync(Endpoint, new { colorScheme = "ocean" }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        var body = new { colorScheme = "company" };
        using var request = new HttpRequestMessage(HttpMethod.Put, Endpoint) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("Preferences_put_company_devuelve_companyColors.json", request, body, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await ReadJsonAsync(response);
        Assert.Equal("company", saved.GetProperty("colorScheme").GetString());
        AssertCompanyColors(saved, BrandColor, ActionColor);
        var read = await client.GetFromJsonAsync<PreferenceBody>(Endpoint, TestContext.Current.CancellationToken);
        Assert.Equal("company", read!.ColorScheme);
    }

    // `companyColors` viaja siempre: la pantalla de perfil muestra la muestra de «Colores de la empresa» sin pedir otra cosa.
    [Fact]
    public async Task CompanyColorsTravelWhateverTheSavedScheme()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        await SaveCompanyColorsAsync(client, BrandColor, ActionColor);

        var response = await client.PutAsJsonAsync(Endpoint, new { colorScheme = "ocean" }, TestContext.Current.CancellationToken);

        var saved = await ReadJsonAsync(response);
        Assert.Equal("ocean", saved.GetProperty("colorScheme").GetString());
        AssertCompanyColors(saved, BrandColor, ActionColor);
    }

    // Spec 2026-12-13 (rebanada 3): cada persona guarda sus Colores personalizados con `colorScheme: custom`.
    [Fact]
    public async Task PutWithCustomColorsSavesThemAndGetReturnsThem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var body = new { colorScheme = "custom", customColors = new { brandColor = "#123abc", actionColor = "#abc123" } };
        using var request = new HttpRequestMessage(HttpMethod.Put, Endpoint) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("Preferences_put_custom_guarda_customColors.json", request, body, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await ReadJsonAsync(response);
        Assert.Equal("custom", saved.GetProperty("colorScheme").GetString());
        AssertCustomColors(saved, "#123ABC", "#ABC123");
        var read = await client.GetFromJsonAsync<JsonElement>(Endpoint, TestContext.Current.CancellationToken);
        Assert.Equal("custom", read.GetProperty("colorScheme").GetString());
        AssertCustomColors(read, "#123ABC", "#ABC123");
    }

    [Fact]
    public async Task SwitchingAwayKeepsTheCustomColorsAndCustomUsesThemAgain()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        (await client.PutAsJsonAsync(
            Endpoint,
            new { colorScheme = "custom", customColors = new { brandColor = "#123ABC", actionColor = "#ABC123" } },
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var away = await client.PutAsJsonAsync(Endpoint, new { colorScheme = "company" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, away.StatusCode);
        var awayBody = await ReadJsonAsync(away);
        Assert.Equal("company", awayBody.GetProperty("colorScheme").GetString());
        AssertCustomColors(awayBody, "#123ABC", "#ABC123");

        var body = new { colorScheme = "custom" };
        using var request = new HttpRequestMessage(HttpMethod.Put, Endpoint) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync(
            "Preferences_put_custom_sin_colores_reusa_los_guardados.json", request, body, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var back = await ReadJsonAsync(response);
        Assert.Equal("custom", back.GetProperty("colorScheme").GetString());
        AssertCustomColors(back, "#123ABC", "#ABC123");
    }

    [Fact]
    public async Task CustomWithoutColorsSentOrSavedIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var body = new { colorScheme = "custom" };
        using var request = new HttpRequestMessage(HttpMethod.Put, Endpoint) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync(
            "Preferences_put_custom_sin_colores_devuelve_422.json", request, body, response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("identity.preference.custom_colors.required", (await ReadJsonAsync(response)).GetProperty("code").GetString());
        var read = await client.GetFromJsonAsync<JsonElement>(Endpoint, TestContext.Current.CancellationToken);
        Assert.Equal("company", read.GetProperty("colorScheme").GetString());
    }

    [Fact]
    public async Task AnInvalidCustomColorIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var body = new { colorScheme = "custom", customColors = new { brandColor = "#12345", actionColor = "#ABC123" } };
        using var request = new HttpRequestMessage(HttpMethod.Put, Endpoint) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync(
            "Preferences_put_customColors_invalido_devuelve_422.json", request, body, response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("identity.preference.custom_colors.invalid", (await ReadJsonAsync(response)).GetProperty("code").GetString());

        var missing = await client.PutAsJsonAsync(
            Endpoint,
            new { colorScheme = "custom", customColors = new { brandColor = "#123ABC" } },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal("identity.preference.custom_colors.invalid", (await ReadJsonAsync(missing)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task SomeoneWithoutCustomColorsGetsNull()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("Preferences_get_sin_personalizados_devuelve_null.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync(response)).GetProperty("customColors").ValueKind);
    }

    [Fact]
    public async Task CustomColorsCanBeSavedWithoutSwitchingScheme()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var response = await client.PutAsJsonAsync(
            Endpoint,
            new { colorScheme = "ocean", customColors = new { brandColor = "#123ABC", actionColor = "#ABC123" } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await ReadJsonAsync(response);
        Assert.Equal("ocean", saved.GetProperty("colorScheme").GetString());
        AssertCustomColors(saved, "#123ABC", "#ABC123");
    }

    // Un PUT sólo con `customColors` no es un PUT vacío (identity.preference.empty): guarda los colores.
    [Fact]
    public async Task APutWithOnlyCustomColorsSavesThem()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);

        // Sin fila previa.
        var first = await client.PutAsJsonAsync(
            Endpoint,
            new { customColors = new { brandColor = "#123ABC", actionColor = "#ABC123" } },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await ReadJsonAsync(first);
        Assert.Equal("company", firstBody.GetProperty("colorScheme").GetString());
        AssertCustomColors(firstBody, "#123ABC", "#ABC123");
        var firstRead = await client.GetFromJsonAsync<JsonElement>(Endpoint, TestContext.Current.CancellationToken);
        Assert.Equal("company", firstRead.GetProperty("colorScheme").GetString());
        AssertCustomColors(firstRead, "#123ABC", "#ABC123");
    }

    [Fact]
    public async Task APutWithOnlyCustomColorsKeepsTheRestOfAnExistingPreference()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        (await client.PutAsJsonAsync(Endpoint, new { mode = "dark" }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();

        var response = await client.PutAsJsonAsync(
            Endpoint,
            new { customColors = new { brandColor = "#123ABC", actionColor = "#ABC123" } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("dark", body.GetProperty("mode").GetString());
        AssertCustomColors(body, "#123ABC", "#ABC123");
        var read = await client.GetFromJsonAsync<JsonElement>(Endpoint, TestContext.Current.CancellationToken);
        Assert.Equal("dark", read.GetProperty("mode").GetString());
        AssertCustomColors(read, "#123ABC", "#ABC123");
    }

    // El camino de actualizar una fila que ya existe: se lee con un GET (la base), no con la respuesta del PUT.
    [Fact]
    public async Task CustomColorsAreUpdatedOnAnExistingPreference()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        await SeedTenantAsync(factory);
        using var client = CreateClient(factory, SubjectId, TenantId);
        (await client.PutAsJsonAsync(Endpoint, new { mode = "dark" }, TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        var empty = await client.GetFromJsonAsync<JsonElement>(Endpoint, TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("customColors").ValueKind);

        (await client.PutAsJsonAsync(
            Endpoint,
            new { customColors = new { brandColor = "#123ABC", actionColor = "#ABC123" } },
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var afterFirst = await client.GetFromJsonAsync<JsonElement>(Endpoint, TestContext.Current.CancellationToken);
        AssertCustomColors(afterFirst, "#123ABC", "#ABC123");

        (await client.PutAsJsonAsync(
            Endpoint,
            new { customColors = new { brandColor = "#0A0B0C", actionColor = "#C0B0A0" } },
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        var afterSecond = await client.GetFromJsonAsync<JsonElement>(Endpoint, TestContext.Current.CancellationToken);
        AssertCustomColors(afterSecond, "#0A0B0C", "#C0B0A0");
        Assert.Equal("dark", afterSecond.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task PutPersistsAndGetReadsItBack()
    {
        // CA-ACC-03-02.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var saved = await client.PutAsJsonAsync(
            Endpoint,
            new PreferenceBody("ocean", "dark"),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var read = await client.GetFromJsonAsync<PreferenceBody>(
            Endpoint,
            TestContext.Current.CancellationToken);
        Assert.NotNull(read);
        Assert.Equal("ocean", read!.ColorScheme);
        Assert.Equal("dark", read.Mode);
    }

    [Fact]
    public async Task PutIsIdempotent()
    {
        // CA-ACC-03-03. Dos veces el mismo cuerpo: 200 las dos, y el estado final es el mismo.
        // Si el upsert insertara en vez de actualizar, la segunda llamada reventaría contra la
        // clave primaria compuesta.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var first = await client.PutAsJsonAsync(
            Endpoint,
            new PreferenceBody("indigo", "dark"),
            TestContext.Current.CancellationToken);
        var second = await client.PutAsJsonAsync(
            Endpoint,
            new PreferenceBody("indigo", "dark"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var read = await client.GetFromJsonAsync<PreferenceBody>(
            Endpoint,
            TestContext.Current.CancellationToken);
        Assert.Equal("indigo", read!.ColorScheme);
    }

    [Fact]
    public async Task PreferencesAreIsolatedPerTenant()
    {
        // CA-ACC-03-04, el criterio que protege la resolución de SDD-OD-17. La misma persona
        // en dos organizaciones tiene dos preferencias, y tocar una no puede mover la otra.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var first = CreateClient(factory, SubjectId, TenantId);
        using var second = CreateClient(factory, SubjectId, OtherTenantId);

        await first.PutAsJsonAsync(
            Endpoint,
            new PreferenceBody("ocean", "dark"),
            TestContext.Current.CancellationToken);
        await second.PutAsJsonAsync(
            Endpoint,
            new PreferenceBody("graphite", "light"),
            TestContext.Current.CancellationToken);

        var fromFirst = await first.GetFromJsonAsync<PreferenceBody>(
            Endpoint,
            TestContext.Current.CancellationToken);
        var fromSecond = await second.GetFromJsonAsync<PreferenceBody>(
            Endpoint,
            TestContext.Current.CancellationToken);

        Assert.Equal("ocean", fromFirst!.ColorScheme);
        Assert.Equal("dark", fromFirst.Mode);
        Assert.Equal("graphite", fromSecond!.ColorScheme);
        Assert.Equal("light", fromSecond.Mode);
    }

    /// <summary>
    /// CA-ACC-03-05/06. <b>Sin tenant, por el camino del stub, la respuesta es `401`, no `403`</b>:
    /// `DevelopmentAuthenticationHandler:22` falla la autenticación cuando `X-Tenant-Id` no
    /// parsea, así que el request nunca llega al endpoint. El `403` que el endpoint devuelve
    /// pertenece al camino real —cookie de sesión más `ExternalClaimsTransformation`, donde una
    /// sesión válida sin membresía activa sí entra sin claim de tenant— y ese camino no es
    /// alcanzable con el stub. Queda cubierto por el runtime, no por esta prueba: escribir un
    /// `Assert` de `403` acá habría verificado una ficción.
    /// </summary>
    [Fact]
    public async Task WithoutTenantTheStubRejectsBeforeReachingTheEndpoint()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", SubjectId);

        var read = await client.GetAsync(Endpoint, TestContext.Current.CancellationToken);
        var write = await client.PutAsJsonAsync(
            Endpoint,
            new PreferenceBody("ocean", "dark"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
    }

    [Fact]
    public async Task WithoutAnySessionItRespondsUnauthorized()
    {
        // CA-ACC-03-05.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = factory.CreateClient();

        var response = await client.GetAsync(Endpoint, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("botanical", "system")]
    [InlineData("botanical", "")]
    [InlineData("Botánica", "light")]
    [InlineData("scheme with spaces", "light")]
    [InlineData("", "light")]
    public async Task InvalidBodyIsRejected(string colorScheme, string mode)
    {
        // CA-ACC-03-07 y CA-ACC-03-08.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var response = await client.PutAsJsonAsync(
            Endpoint,
            new PreferenceBody(colorScheme, mode),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task AnUnknownButWellFormedSchemeIsAccepted()
    {
        // CA-ACC-03-09. El catálogo de esquemas es del frontend: si el backend lo duplicara,
        // agregar un color pasaría a necesitar un deploy de la API.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var response = await client.PutAsJsonAsync(
            Endpoint,
            new PreferenceBody("midnight-2", "dark"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed record FullBody(string ColorScheme, string Mode, bool MessageSound);

    // Spec 2026-10-14 (Mensajería en tiempo real), decisión 7 y contrato §2.2: `messageSound` viaja con el tema; el PUT
    // acepta cada campo por separado y conserva lo que no viene, para que el interruptor del sonido y el tema de otra
    // pestaña no se pisen.
    [Fact]
    public async Task GetCarriesTheMessageSoundOnByDefault()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var body = await client.GetFromJsonAsync<FullBody>(Endpoint, TestContext.Current.CancellationToken);

        Assert.True(body!.MessageSound);
    }

    [Fact]
    public async Task EachFieldIsSavedOnItsOwnAndTheOthersAreKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var muted = await client.PutAsJsonAsync(Endpoint, new { messageSound = false }, TestContext.Current.CancellationToken);
        var themed = await client.PutAsJsonAsync(Endpoint, new { colorScheme = "ocean", mode = "dark" }, TestContext.Current.CancellationToken);
        var read = await client.GetFromJsonAsync<FullBody>(Endpoint, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, muted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, themed.StatusCode);
        Assert.Equal(new FullBody("ocean", "dark", false), read);
    }

    [Fact]
    public async Task ASoundOnlyPutKeepsTheThemeAndAnEmptyBodyIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);
        await client.PutAsJsonAsync(Endpoint, new { colorScheme = "indigo", mode = "dark" }, TestContext.Current.CancellationToken);

        var muted = await client.PutAsJsonAsync(Endpoint, new { messageSound = false }, TestContext.Current.CancellationToken);
        var empty = await client.PutAsJsonAsync(Endpoint, new { }, TestContext.Current.CancellationToken);
        var read = await client.GetFromJsonAsync<FullBody>(Endpoint, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, muted.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        Assert.Equal(new FullBody("indigo", "dark", false), read);
    }

    // Spec 2026-11-22 (i18n). El tenant del stub no tiene fila en Tenancy, así que su idioma es el
    // valor por defecto (es-419): el efectivo de quien nunca eligió es ése.
    private sealed record LanguageBody(string? Language, string EffectiveLanguage);

    [Fact]
    public async Task SomeoneWhoNeverChoseFollowsTheTenantLanguage()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var read = await client.GetFromJsonAsync<LanguageBody>(Endpoint, TestContext.Current.CancellationToken);

        Assert.Equal(new LanguageBody(null, "es-419"), read);
    }

    [Fact]
    public async Task ALanguageIsSavedOnItsOwnAndTheThemeIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);
        await client.PutAsJsonAsync(Endpoint, new { colorScheme = "ocean", mode = "dark" }, TestContext.Current.CancellationToken);

        var saved = await client.PutAsJsonAsync(Endpoint, new { language = "es-es" }, TestContext.Current.CancellationToken);
        var language = await client.GetFromJsonAsync<LanguageBody>(Endpoint, TestContext.Current.CancellationToken);
        var theme = await client.GetFromJsonAsync<FullBody>(Endpoint, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(new LanguageBody("es-ES", "es-ES"), language);
        Assert.Equal(new FullBody("ocean", "dark", true), theme);
    }

    // Un PUT sin idioma no lo toca; uno con "" vuelve al del tenant.
    [Fact]
    public async Task AnEmptyLanguageGoesBackToTheTenantAndAMissingOneIsKept()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);
        await client.PutAsJsonAsync(Endpoint, new { language = "es-ES" }, TestContext.Current.CancellationToken);

        await client.PutAsJsonAsync(Endpoint, new { messageSound = false }, TestContext.Current.CancellationToken);
        var kept = await client.GetFromJsonAsync<LanguageBody>(Endpoint, TestContext.Current.CancellationToken);
        var cleared = await client.PutAsJsonAsync(Endpoint, new { language = "" }, TestContext.Current.CancellationToken);
        var clearedBody = await cleared.Content.ReadFromJsonAsync<LanguageBody>(TestContext.Current.CancellationToken);

        Assert.Equal(new LanguageBody("es-ES", "es-ES"), kept);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(new LanguageBody(null, "es-419"), clearedBody);
    }

    [Fact]
    public async Task AnUnsupportedLanguageIsA422WithTheDomainCode()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedUserAsync(factory, SubjectId);
        using var client = CreateClient(factory, SubjectId, TenantId);

        var response = await client.PutAsJsonAsync(Endpoint, new { language = "es-CO" }, TestContext.Current.CancellationToken);
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("identity.preference.language.invalid", problem.GetProperty("code").GetString());
    }

    /// <summary>
    /// La preferencia tiene FK a <c>identity.users</c>, y el subject que inventa el stub no
    /// existe en la base. Sin esto, todo <c>PUT</c> revienta contra la clave foránea con un
    /// `500` — que es exactamente lo que pasó la primera vez que corrieron estas pruebas.
    /// </summary>
    private static async Task SeedUserAsync(QepApiFactory factory, string userId)
    {
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var identifier = new UserId(Guid.Parse(userId));
        if (await dbContext.Users.FindAsync(
                [identifier],
                TestContext.Current.CancellationToken) is not null)
        {
            return;
        }

        dbContext.Users.Add(User.CreateInvited(
            identifier,
            $"user-{identifier.Value:N}@example.com",
            DateTimeOffset.UtcNow));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>El tenant del stub de esta clase, con fila en Tenancy: sin ella no hay colores que configurar.</summary>
    private static async Task SeedTenantAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        dbContext.Tenants.Add(Modules.Tenancy.Domain.Tenant.Create(
            new Modules.Tenancy.Domain.TenantId(Guid.Parse(TenantId)),
            $"t-{Guid.NewGuid():N}",
            "QCode Demo",
            "es-CO",
            "America/Bogota",
            "yyyy-MM-dd",
            Modules.Tenancy.Domain.MembershipId.New(),
            DateTimeOffset.UtcNow));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Guarda los colores por la ruta real de /settings, con el etag vigente de su sección.</summary>
    private static async Task SaveCompanyColorsAsync(HttpClient client, string brandColor, string actionColor)
    {
        var settings = await client.GetFromJsonAsync<JsonElement>(SettingsEndpoint, TestContext.Current.CancellationToken);
        var etag = settings.GetProperty("sectionETags").GetProperty("appearance").GetString();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{SettingsEndpoint}/appearance")
        {
            Content = JsonContent.Create(new { brandColor, actionColor }),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{etag}\"");
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    private static void AssertCompanyColors(JsonElement preferences, string brandColor, string actionColor)
    {
        var colors = preferences.GetProperty("companyColors");
        Assert.Equal(brandColor, colors.GetProperty("brandColor").GetString());
        Assert.Equal(actionColor, colors.GetProperty("actionColor").GetString());
    }

    private static void AssertCustomColors(JsonElement preferences, string brandColor, string actionColor)
    {
        var colors = preferences.GetProperty("customColors");
        Assert.Equal(brandColor, colors.GetProperty("brandColor").GetString());
        Assert.Equal(actionColor, colors.GetProperty("actionColor").GetString());
    }

    private static async Task<PostgreSqlContainer> StartDatabaseAsync()
    {
        return await MigratedPostgres.StartAsync(
            async connectionString =>
            {
                await using var factory = new QepApiFactory(connectionString);
                _ = factory.Services;
            },
            TestContext.Current.CancellationToken);
    }

    private static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        return client;
    }

    private sealed class QepApiFactory(string connectionString)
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
            // Fijado y no heredado, por SDD-CT-17: con el proveedor de correo de
            // appsettings.json y sus credenciales ausentes, el validador de opciones tira la
            // aplicación al arrancar y todas las pruebas mueren antes de su aserción.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
        }
    }
}
