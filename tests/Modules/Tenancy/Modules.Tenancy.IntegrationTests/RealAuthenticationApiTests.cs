using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Modules.Authorization.Domain;
using Modules.Authorization.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

// Ejercita la rama de autenticación real (sin el stub de desarrollo) — todas las demás
// pruebas de integración de este proyecto corren con Authentication:UseDevelopmentStub
// en true por defecto (entorno Development), así que ninguna toca de verdad
// SessionCookieAuthenticationHandler, el pinning del esquema GoogleBearer,
// RequireCsrfHeaderMiddleware ni SessionRevocationWorker. Esta suite se auto-emite un JWT
// con forma de Google (Authentication:TestSigningKey — ver QepAuthenticationRegistration.AddQepAuthentication)
// así que nunca depende del endpoint de discovery OIDC vivo de Google.
public sealed class RealAuthenticationApiTests
{
    private const string Issuer = "https://accounts.google.com";
    private const string Audience = "test-audience";
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(30);
    private static readonly byte[] SigningKeyBytes = RandomNumberGenerator.GetBytes(32);
    private static readonly string SigningKeyBase64 = Convert.ToBase64String(SigningKeyBytes);
    private static readonly string[] AdvisorRoles = ["advisor"];
    private static readonly string[] AdminRoles = ["admin"];

    [Fact]
    public async Task SessionCookieAuthenticatesOrdinaryEndpointsWithoutTheBearerToken()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v1/tenants/{tenantId}/settings");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        var response = await owner.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Spec 2026-10-07: el camino real, ExternalClaimsTransformation -> AuthorizationService. Mismo
    // cliente y misma cookie antes y después: los permisos se resuelven en cada request.
    [Fact]
    public async Task TurningCatalogOffForbidsProductsThroughTheCookie()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);
        Assert.Equal(HttpStatusCode.OK, (await GetProductsAsync(owner, tenantId)).StatusCode);

        // Tercera copia deliberada del apagado (TenantModulesApiTests, QuotationsApiHarness): cada
        // ensamblado de pruebas tiene su propia fábrica y no hay proyecto compartido. Desde el spec
        // 2026-10-08 §3 apagar deja la fila inactiva, no la borra.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            var id = new TenantId(tenantId);
            var now = DateTimeOffset.UtcNow;
            await dbContext.TenantModules
                .Where(module => module.TenantId == id && module.ModuleKey == TenantModuleKeys.Catalog)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(module => module.Status, TenantModuleStatus.Inactive)
                        .SetProperty(module => module.StatusChangedAt, now),
                    TestContext.Current.CancellationToken);
            // El bump que da el handler real (ChangeTenantModules): la caché de permisos del pod sirve lo resuelto en el
            // GET de arriba hasta 60 s, y un UPDATE directo no la entera.
            await scope.ServiceProvider.GetRequiredService<ITenantAccessVersion>()
                .BumpAsync(tenantId, TestContext.Current.CancellationToken);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await GetProductsAsync(owner, tenantId)).StatusCode);
    }

    private static async Task<HttpResponseMessage> GetProductsAsync(HttpClient client, Guid tenantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{tenantId}/catalog/products");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    // Spec 2026-10-08 §4 y criterio 5: misma cookie antes y después; los permisos se resuelven en cada
    // request y la sesión se arma de nuevo en /auth/me. Reactivar deja todo como estaba (D8).
    [Fact]
    public async Task ASuspendedTenantLeavesTheSessionAndForbidsTheCookieUntilReactivated()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);

        await SetTenantStatusAsync(factory, tenantId, suspend: true);

        var session = await owner.GetFromJsonAsync<SessionPayload>("/api/v1/auth/me", TestContext.Current.CancellationToken);
        Assert.DoesNotContain(session!.ActiveTenants, tenant => tenant.TenantId == tenantId);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetSettingsAsync(owner, tenantId)).StatusCode);

        await SetTenantStatusAsync(factory, tenantId, suspend: false);

        session = await owner.GetFromJsonAsync<SessionPayload>("/api/v1/auth/me", TestContext.Current.CancellationToken);
        Assert.Contains(session!.ActiveTenants, tenant => tenant.TenantId == tenantId);
        Assert.Equal(HttpStatusCode.OK, (await GetSettingsAsync(owner, tenantId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetProductsAsync(owner, tenantId)).StatusCode);   // módulos intactos
    }

    // Spec «Errores y casos borde» y criterio 2: un rol personalizado con operator.* insertado por SQL,
    // fuera del tenant operador, no abre la consola. El filtro corre en ResolvePermissionsAsync.
    [Fact]
    public async Task ACustomRoleWithOperatorPermissionsDoesNotOpenTheConsole()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString(), operatorTenantId: Guid.CreateVersion7());
        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<AuthorizationDbContext>();
            roles.Roles.Add(Role.Create(RoleId.New(), tenantId, "operador-falso", "Operador falso", "",
                [OperatorPermissions.TenantsRead], DateTimeOffset.UtcNow));
            await roles.SaveChangesAsync(TestContext.Current.CancellationToken);
            await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE tenancy.memberships SET roles = array_append(roles, 'operador-falso') WHERE tenant_id = {tenantId}",
                TestContext.Current.CancellationToken);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{tenantId}/operator/tenants");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        var response = await owner.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Spec 2026-10-30 §5.2: la cookie no entra a la API externa, ni X-Api-Key a una ruta interna. Con el stub apagado, que es
    // como corre producción: en modo stub el esquema por defecto es otro y la prueba no probaría nada.
    [Fact]
    public async Task AValidSessionCookieCannotEnterTheExternalApi()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);
        Assert.Equal(HttpStatusCode.OK, (await GetSettingsAsync(owner, tenantId)).StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/external/whatsapp/connections");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        var response = await owner.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("external.auth.invalid_key", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AnApiKeyCannotEnterAnInternalRoute()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (_, tenantId) = await RegisterOwnerAndTenantAsync(factory);
        var material = Modules.ApiAccess.Domain.ApiKeyMaterial.Generate();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Modules.ApiAccess.Application.IApiKeyRepository>().Add(
                Modules.ApiAccess.Domain.ApiKey.Create(
                    tenantId, "ERP", material, ["whatsapp.templates.send"], null, null, Guid.CreateVersion7(), DateTimeOffset.UtcNow));
            await scope.ServiceProvider.GetRequiredService<Modules.ApiAccess.Application.IApiAccessUnitOfWork>()
                .SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // La clave es buena: el verificador la acepta. Aun así una ruta interna no la lee.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var verification = await scope.ServiceProvider.GetRequiredService<Modules.ApiAccess.Application.IApiKeyVerifier>()
                .VerifyAsync(material.Plaintext, TestContext.Current.CancellationToken);
            Assert.NotNull(verification.Key);
        }

        using var anonymous = CreateClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{tenantId}/settings");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        request.Headers.Add("X-Api-Key", material.Plaintext);
        var response = await anonymous.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Política de respaldo (spec 2026-12-11): una ruta externa que no existe, o con un método no permitido, no tiene metadatos de
    // autorización y cae en el respaldo. Con una clave VÁLIDA el respaldo debe aceptar el esquema de la clave de API y dejar que el
    // request termine en 404/405; el anónimo sigue viendo 401. Con el stub apagado: en modo stub el esquema por defecto es otro.
    [Theory]
    [InlineData("GET", "/api/v1/external/whatsapp/no-such-route", HttpStatusCode.NotFound)]
    [InlineData("GET", "/api/v1/external/whatsapp/messages", HttpStatusCode.MethodNotAllowed)]
    public async Task AValidApiKeyReachesNotFoundAndMethodNotAllowedOnTheExternalApi(
        string method, string path, HttpStatusCode expected)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (_, tenantId) = await RegisterOwnerAndTenantAsync(factory);
        var material = Modules.ApiAccess.Domain.ApiKeyMaterial.Generate();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Modules.ApiAccess.Application.IApiKeyRepository>().Add(
                Modules.ApiAccess.Domain.ApiKey.Create(
                    tenantId, "ERP", material, ["whatsapp.templates.send"], null, null, Guid.CreateVersion7(), DateTimeOffset.UtcNow));
            await scope.ServiceProvider.GetRequiredService<Modules.ApiAccess.Application.IApiAccessUnitOfWork>()
                .SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using var client = CreateClient(factory);
        using var withKey = new HttpRequestMessage(new HttpMethod(method), path);
        withKey.Headers.Add("X-Api-Key", material.Plaintext);
        var keyed = await client.SendAsync(withKey, TestContext.Current.CancellationToken);
        Assert.Equal(expected, keyed.StatusCode);

        using var withoutKey = new HttpRequestMessage(new HttpMethod(method), path);
        var anonymous = await client.SendAsync(withoutKey, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    private static async Task<HttpResponseMessage> GetSettingsAsync(HttpClient client, Guid tenantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{tenantId}/settings");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    // Por el agregado, no por SQL: es el mismo camino que usará el handler de la consola. Y con el bump de la versión de acceso
    // que ese handler da (ChangeTenantStatus): sin él, la caché de permisos del pod seguiría sirviendo lo de antes hasta 60 s.
    private static async Task SetTenantStatusAsync(QepApiFactory factory, Guid tenantId, bool suspend)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new TenantId(tenantId);
        var tenant = await dbContext.Tenants.SingleAsync(value => value.Id == id, TestContext.Current.CancellationToken);
        if (suspend)
        {
            tenant.Suspend(ChangeReason.Nonpayment, DateTimeOffset.UtcNow);
        }
        else
        {
            tenant.Reactivate(ChangeReason.Correction, DateTimeOffset.UtcNow);
        }

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<ITenantAccessVersion>()
            .BumpAsync(tenantId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GoogleBearerTokenCannotAuthenticateAnOrdinaryEndpoint()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);
        var url = $"/api/v1/tenants/{tenantId}/settings";

        // El control positivo, y no es decorado: mientras SDD-CT-14 estuvo abierta TODO el flujo
        // respondía Unauthorized, así que esta prueba pasaba esperando exactamente lo que estaba
        // roto — verde sin verificar nada. Afirmar primero que el MISMO endpoint sí responde con
        // la cookie es lo que hace que el 401 de abajo signifique «lo rechazó el pinning de
        // esquema» y no «acá no entra nadie».
        using var withCookie = new HttpRequestMessage(HttpMethod.Get, url);
        withCookie.Headers.Add("X-Tenant-Id", tenantId.ToString());
        var allowed = await owner.SendAsync(withCookie, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        // Un cliente nuevo sin cookie, sólo con un bearer token de Google todavía válido —
        // este es exactamente el bypass que la separación de esquemas GoogleBearer/QepSession
        // (QepAuthenticationRegistration.AddQepAuthentication) existe para impedir.
        using var bearerOnlyClient = CreateClient(factory);
        var token = IssueGoogleIdToken(Guid.NewGuid().ToString(), NewEmail(), emailVerified: true);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());

        var response = await bearerOnlyClient.SendAsync(
            request,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task MutatingRequestWithoutCsrfHeaderIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);
        var etag = await GetSettingsEtagAsync(owner, tenantId);

        using var withoutHeader = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/v1/tenants/{tenantId}/settings")
        {
            Content = JsonContent.Create(NewSettingsBody()),
        };
        withoutHeader.Headers.Add("X-Tenant-Id", tenantId.ToString());
        withoutHeader.Headers.TryAddWithoutValidation("If-Match", etag);
        var rejected = await owner.SendAsync(
            withoutHeader,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);

        using var withHeader = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/v1/tenants/{tenantId}/settings")
        {
            Content = JsonContent.Create(NewSettingsBody()),
        };
        withHeader.Headers.Add("X-Tenant-Id", tenantId.ToString());
        withHeader.Headers.Add("X-Qep-Client", "web");
        withHeader.Headers.TryAddWithoutValidation("If-Match", etag);
        var accepted = await owner.SendAsync(withHeader, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    // La importación de clientes lleva DisableAntiforgery —lo exige el binding de IFormFile—, y eso
    // apaga los tokens de antiforgery de ASP.NET, no la defensa por header. Un multipart POST es un
    // request simple, sin preflight: desde una app hermana bajo *.qcode.co, que es el mismo sitio,
    // viajaría con la cookie SameSite=Lax. Sólo X-Qep-Client lo frena. Sin sesión alcanza: la
    // defensa CSRF corre antes de la autenticación.
    [Fact]
    public async Task MultipartImportWithoutCsrfHeaderIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var url = $"/api/v1/tenants/{Guid.NewGuid()}/customers/import";

        using var withoutHeader = new HttpRequestMessage(HttpMethod.Post, url) { Content = ImportUpload() };
        var rejected = await client.SendAsync(withoutHeader, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<ProblemPayload>(
            TestContext.Current.CancellationToken);
        Assert.Equal("Missing required client header.", problem?.Title);

        using var withHeader = new HttpRequestMessage(HttpMethod.Post, url) { Content = ImportUpload() };
        withHeader.Headers.Add("X-Qep-Client", "web");
        var passed = await client.SendAsync(withHeader, TestContext.Current.CancellationToken);

        // Pasó la defensa CSRF y la frenó la autenticación: no hay sesión.
        Assert.Equal(HttpStatusCode.Unauthorized, passed.StatusCode);
    }

    private static MultipartFormDataContent ImportUpload()
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[32]);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(file, "file", "clientes.xlsx");
        return content;
    }

    // Spec 2026-10-11 §6.1: la nota de voz lleva DisableAntiforgery por el mismo motivo que /import, y un multipart POST
    // es un request simple, sin preflight. Sólo X-Qep-Client lo frena. La defensa corre antes de la autenticación.
    [Fact]
    public async Task VoiceNoteWithoutCsrfHeaderIsRejected()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory);
        var url = $"/api/v1/tenants/{Guid.NewGuid()}/messaging/conversations/{Guid.NewGuid()}/messages/audio";

        using var withoutHeader = new HttpRequestMessage(HttpMethod.Post, url) { Content = VoiceUpload() };
        var rejected = await client.SendAsync(withoutHeader, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<ProblemPayload>(TestContext.Current.CancellationToken);
        Assert.Equal("Missing required client header.", problem?.Title);

        using var withHeader = new HttpRequestMessage(HttpMethod.Post, url) { Content = VoiceUpload() };
        withHeader.Headers.Add("X-Qep-Client", "web");
        var passed = await client.SendAsync(withHeader, TestContext.Current.CancellationToken);

        // Pasó la defensa CSRF y la frenó la autenticación: no hay sesión.
        Assert.Equal(HttpStatusCode.Unauthorized, passed.StatusCode);
    }

    private static MultipartFormDataContent VoiceUpload()
    {
        var content = new MultipartFormDataContent { { new StringContent(Guid.NewGuid().ToString()), "clientId" } };
        var file = new ByteArrayContent("OggS"u8.ToArray());
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/ogg");
        content.Add(file, "file", "voice.ogg");
        return content;
    }

    private sealed record ProblemPayload(string? Title);

    [Fact]
    public async Task LogoutRevokesTheSessionCookie()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (owner, _) = await RegisterOwnerAndTenantAsync(factory);

        using var logoutRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/auth/logout");
        logoutRequest.Headers.Add("X-Qep-Client", "web");
        var logoutResponse = await owner.SendAsync(
            logoutRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);

        var meResponse = await owner.GetAsync(
            "/api/v1/auth/me",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, meResponse.StatusCode);
    }

    [Fact]
    public async Task SuspendingMembershipRevokesTheMembersActiveSession()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);

        // El owner invita a un segundo usuario real, que después entra de verdad (también
        // por el /auth/session fijado a GoogleBearer, estableciendo su propia
        // cookie de sesión) — el atajo "confiar en cualquier header" del stub de desarrollo
        // no existe en esta rama, así que esto es un invitar+aceptar+entrar completo y real.
        var memberEmail = NewEmail();
        using var inviteRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/tenants/{tenantId}/memberships")
        {
            Content = JsonContent.Create(new { email = memberEmail, displayName = "Ana Pérez", roles = AdvisorRoles }),
        };
        inviteRequest.Headers.Add("X-Tenant-Id", tenantId.ToString());
        inviteRequest.Headers.Add("X-Qep-Client", "web");
        var inviteResponse = await owner.SendAsync(
            inviteRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, inviteResponse.StatusCode);
        var invited = await inviteResponse.Content.ReadFromJsonAsync<MembershipPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(invited);

        using var member = CreateClient(factory);
        var memberToken = IssueGoogleIdToken(
            Guid.NewGuid().ToString(),
            memberEmail,
            emailVerified: true);
        using var loginRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/auth/session");
        loginRequest.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", memberToken);
        loginRequest.Headers.Add("X-Qep-Client", "web");
        var loginResponse = await member.SendAsync(
            loginRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        // Confirmar que la sesión del miembro está viva antes de suspenderlo.
        var beforeSuspend = await member.GetAsync(
            "/api/v1/auth/me",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, beforeSuspend.StatusCode);

        using var suspendRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/tenants/{tenantId}/memberships/{invited!.Id}/suspend");
        suspendRequest.Headers.Add("X-Tenant-Id", tenantId.ToString());
        suspendRequest.Headers.Add("X-Qep-Client", "web");
        var suspendResponse = await owner.SendAsync(
            suspendRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, suspendResponse.StatusCode);

        // SessionRevocationWorker consume tenancy.membership-suspended.v1 del
        // outbox por temporizador (ver SessionRevocationWorker) — sondear hasta que la
        // cookie de sesión del miembro deje de autenticar.
        await WaitUntilAsync(async () =>
        {
            var response = await member.GetAsync(
                "/api/v1/auth/me",
                TestContext.Current.CancellationToken);
            return response.StatusCode == HttpStatusCode.Unauthorized;
        });
    }

    [Fact]
    public async Task RoleDowngradeRemovesPermissionsOnTheNextRequest()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);

        var secondOwnerEmail = NewEmail();
        using var inviteRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/tenants/{tenantId}/memberships")
        {
            Content = JsonContent.Create(new { email = secondOwnerEmail, displayName = "Ana Pérez", roles = AdvisorRoles }),
        };
        inviteRequest.Headers.Add("X-Tenant-Id", tenantId.ToString());
        inviteRequest.Headers.Add("X-Qep-Client", "web");
        var inviteResponse = await owner.SendAsync(
            inviteRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, inviteResponse.StatusCode);
        var invited = await inviteResponse.Content.ReadFromJsonAsync<MembershipPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(invited);

        // Se invita como advisor y se promueve después por traspaso explícito: lo que se
        // ejercita acá es el PUT de roles con auth real, no la invitación (que hoy admite
        // cualquier rol del catálogo).
        using var promoteRequest = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/v1/tenants/{tenantId}/memberships/{invited!.Id}/roles")
        {
            Content = JsonContent.Create(new { roles = AdminRoles }),
        };
        promoteRequest.Headers.Add("X-Tenant-Id", tenantId.ToString());
        promoteRequest.Headers.Add("X-Qep-Client", "web");
        promoteRequest.Headers.TryAddWithoutValidation("If-Match", $"\"{invited.Version}\"");
        var promoteResponse = await owner.SendAsync(
            promoteRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, promoteResponse.StatusCode);

        using var secondOwner = CreateClient(factory);
        var token = IssueGoogleIdToken(
            Guid.NewGuid().ToString(),
            secondOwnerEmail,
            emailVerified: true);
        using var loginRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/auth/session");
        loginRequest.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        loginRequest.Headers.Add("X-Qep-Client", "web");
        var loginResponse = await secondOwner.SendAsync(
            loginRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        using var beforeDowngrade = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/tenants/{tenantId}/memberships")
        {
            Content = JsonContent.Create(new { email = NewEmail(), displayName = "Ana Pérez", roles = AdvisorRoles }),
        };
        beforeDowngrade.Headers.Add("X-Tenant-Id", tenantId.ToString());
        beforeDowngrade.Headers.Add("X-Qep-Client", "web");
        var allowed = await secondOwner.SendAsync(
            beforeDowngrade,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);

        var activeSecondOwner = await FindMembershipAsync(owner, tenantId, invited!.Id);
        using var downgradeRequest = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/v1/tenants/{tenantId}/memberships/{invited.Id}/roles")
        {
            Content = JsonContent.Create(new { roles = AdvisorRoles }),
        };
        downgradeRequest.Headers.Add("X-Tenant-Id", tenantId.ToString());
        downgradeRequest.Headers.Add("X-Qep-Client", "web");
        downgradeRequest.Headers.TryAddWithoutValidation(
            "If-Match",
            $"\"{activeSecondOwner.Version}\"");
        var downgradeResponse = await owner.SendAsync(
            downgradeRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, downgradeResponse.StatusCode);

        using var afterDowngrade = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/tenants/{tenantId}/memberships")
        {
            Content = JsonContent.Create(new { email = NewEmail(), displayName = "Ana Pérez", roles = AdvisorRoles }),
        };
        afterDowngrade.Headers.Add("X-Tenant-Id", tenantId.ToString());
        afterDowngrade.Headers.Add("X-Qep-Client", "web");
        var denied = await secondOwner.SendAsync(
            afterDowngrade,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task CurrentSessionListsTheOwnersRolesWithCatalogDisplayNames()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);

        // /auth/me se ejercita acá y no en AuthSessionApiTests: con el stub de desarrollo el
        // principal nunca recibe qep_sub (ExternalClaimsTransformation.cs:31-36) y el endpoint
        // responde 401.
        var response = await owner.GetAsync(
            "/api/v1/auth/me",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(session);

        var tenant = Assert.Single(session!.ActiveTenants);
        Assert.Equal(tenantId, tenant.TenantId);
        // El owner de registro entra con admin (TenantRegistrationService.cs:16).
        Assert.NotNull(tenant.Roles);
        Assert.Equal(new[] { new SessionRolePayload("admin", "Administrador") }, tenant.Roles);
    }

    // Spec D2: the frontend keeps no currency list; it reads it here, before the first paint.
    [Fact]
    public async Task CurrentSessionCarriesTheCurrencyCatalogue()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (owner, _) = await RegisterOwnerAndTenantAsync(factory);

        var session = await owner.GetFromJsonAsync<JsonElement>(
            "/api/v1/auth/me", TestContext.Current.CancellationToken);

        var currencies = session.GetProperty("currencies");
        List<string?> codes = ["COP", "USD", "EUR"];
        Assert.Equal(
            codes,
            currencies.EnumerateArray().Select(currency => currency.GetProperty("code").GetString()).ToList());
        Assert.Equal("US$", currencies[1].GetProperty("symbol").GetString());
        Assert.Equal(2, currencies[1].GetProperty("decimals").GetInt32());
    }

    [Fact]
    public async Task CurrentSessionCarriesEachTenantsCurrenciesInUse()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);

        using var create = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/{tenantId}/catalog/products")
        {
            // Variantes (Catalog, Tarea 5): código y precio van en la única variante.
            Content = JsonContent.Create(new
            {
                name = "Vela de soja",
                variants = new[]
                {
                    new { code = "VS-001", pricing = new { prices = new Dictionary<string, decimal> { ["EUR"] = 9m } } },
                },
            }),
        };
        create.Headers.Add("X-Tenant-Id", tenantId.ToString());
        create.Headers.Add("X-Qep-Client", "web");
        (await owner.SendAsync(create, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var session = await owner.GetFromJsonAsync<JsonElement>("/api/v1/auth/me", TestContext.Current.CancellationToken);

        var tenant = Assert.Single(session.GetProperty("activeTenants").EnumerateArray());
        Assert.Equal(
            ["EUR"],
            tenant.GetProperty("currenciesInUse").EnumerateArray().Select(code => code.GetString()!).ToArray());
    }

    // Final review 2026-10-08: el formato regional viaja en /auth/me para que llegue a todo
    // miembro —GET /settings exige tenancy.settings.read y cashier no lo tiene— y antes de la
    // primera pintura.
    [Fact]
    public async Task CurrentSessionCarriesEachTenantsRegionalSettings()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());

        var (owner, tenantId) = await RegisterOwnerAndTenantAsync(factory);
        var etag = await GetSettingsEtagAsync(owner, tenantId);

        using var update = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/v1/tenants/{tenantId}/settings")
        {
            Content = JsonContent.Create(new
            {
                displayName = "Regional Co",
                defaultCulture = "es-CO",
                timeZone = "America/New_York",
                dateFormat = "MM/dd/yyyy",
                defaultCurrency = "USD",
                numberFormat = "1,234.56",
            }),
        };
        update.Headers.Add("X-Tenant-Id", tenantId.ToString());
        update.Headers.Add("X-Qep-Client", "web");
        update.Headers.TryAddWithoutValidation("If-Match", etag);
        var updated = await owner.SendAsync(update, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var session = await owner.GetFromJsonAsync<RegionalSessionPayload>(
            "/api/v1/auth/me",
            TestContext.Current.CancellationToken);

        var tenant = Assert.Single(session!.ActiveTenants);
        Assert.Equal(tenantId, tenant.TenantId);
        Assert.Equal("America/New_York", tenant.TimeZone);
        Assert.Equal("MM/dd/yyyy", tenant.DateFormat);
        Assert.Equal("USD", tenant.DefaultCurrency);
        Assert.Equal("1,234.56", tenant.NumberFormat);
    }

    // Todo cliente de esta suite se crea acá, y sobre https. Ver CreateClient.
    private static async Task<(HttpClient Client, Guid TenantId)> RegisterOwnerAndTenantAsync(
        QepApiFactory factory)
    {
        var client = CreateClient(factory);
        var token = IssueGoogleIdToken(Guid.NewGuid().ToString(), NewEmail(), emailVerified: true);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/auth/register-tenant")
        {
            Content = JsonContent.Create(new
            {
                displayName = "Real Auth Test Co",
                slug = $"real-auth-{Guid.NewGuid():N}"[..24],
                defaultCulture = "es-CO",
                timeZone = "America/Bogota",
                dateFormat = "yyyy-MM-dd",
            }),
        };
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Qep-Client", "web");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var registered = await response.Content.ReadFromJsonAsync<RegisterTenantPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(registered);
        return (client, registered!.TenantId);
    }

    private static async Task<string> GetSettingsEtagAsync(HttpClient client, Guid tenantId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v1/tenants/{tenantId}/settings");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(response.Headers.ETag);
        return response.Headers.ETag!.Tag;
    }

    private static async Task<MembershipPayload> FindMembershipAsync(
        HttpClient client,
        Guid tenantId,
        Guid membershipId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v1/tenants/{tenantId}/memberships");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = await response.Content.ReadFromJsonAsync<MembershipListPayload>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(list);
        return Assert.Single(list!.Items, membership => membership.Id == membershipId);
    }

    private static object NewSettingsBody() => new
    {
        displayName = $"QCode {Guid.NewGuid():N}"[..24],
        defaultCulture = "es-CO",
        timeZone = "America/Bogota",
        dateFormat = "dd/MM/yyyy",
        defaultCurrency = "COP",
        numberFormat = "1.234,56",
    };

    private static string NewEmail() => $"real-auth-{Guid.NewGuid():N}@example.com";

    private static string IssueGoogleIdToken(string subject, string email, bool emailVerified)
    {
        var handler = new JwtSecurityTokenHandler();
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(SigningKeyBytes),
            SecurityAlgorithms.HmacSha256);
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims:
            [
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("email_verified", emailVerified ? "true" : "false"),
            ],
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(30),
            signingCredentials: credentials);
        return handler.WriteToken(token);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < PollTimeout)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        }

        Assert.Fail($"Condition was not met within {PollTimeout.TotalSeconds:0} seconds.");
    }

    private sealed record RegisterTenantPayload(Guid TenantId, Guid OwnerUserId);

    private sealed record MembershipPayload(Guid Id, Guid UserId, long Version);

    /// <summary>El listado viaja envuelto, con los conteos por estado al lado.</summary>
    private sealed record MembershipListPayload(
        IReadOnlyList<MembershipPayload> Items);

    private sealed record SessionPayload(IReadOnlyList<ActiveTenantPayload> ActiveTenants);

    // Roles nullable: un backend que no manda el campo deserializa a null y la prueba lo
    // reporta como tal.
    private sealed record ActiveTenantPayload(
        Guid TenantId,
        IReadOnlyList<SessionRolePayload>? Roles);

    private sealed record SessionRolePayload(string Role, string DisplayName);

    private sealed record RegionalSessionPayload(IReadOnlyList<RegionalTenantPayload> ActiveTenants);

    // Nullable: un backend que no manda los campos deserializa a null y la prueba lo reporta.
    private sealed record RegionalTenantPayload(
        Guid TenantId,
        string? TimeZone,
        string? DateFormat,
        string? DefaultCurrency,
        string? NumberFormat);

    /// <summary>
    /// Cliente sobre **https**, y no es cosmético: es lo que hace que la cookie de sesión viaje.
    ///
    /// `SessionCookieWriter` marca la cookie `Secure` en todo entorno que no sea `Development` ni
    /// `Local` (`SessionCookieWriter.cs:20`), y esta suite corre a propósito en `IntegrationTests`
    /// para ejercitar la rama de auth real. Con el `http://localhost` que
    /// `WebApplicationFactory` usa por defecto, el `CookieContainer` **acepta** la cookie y
    /// **no la reenvía**: el servidor la emite, el cliente la guarda, y ningún request posterior
    /// la lleva. El síntoma es `Unauthorized` en cualquier punto del flujo, que no se parece en
    /// nada a su causa — y fue `SDD-CT-14` durante cuatro slices.
    ///
    /// Centralizado para que no se desincronice, por el mismo criterio con el que
    /// `SessionCookieWriter` centraliza los flags de la cookie del lado del servidor.
    /// </summary>
    private static HttpClient CreateClient(QepApiFactory factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    private sealed class QepApiFactory(string connectionString, Guid? operatorTenantId = null)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // No "Development": fuera de ese entorno UseDevelopmentStub queda apagado por
            // defecto, así que esto ejercita la rama real GoogleBearer/QepSession — ver
            // QepAuthenticationRegistration.AddQepAuthentication.
            //
            // Tampoco "Local", que es lo que era antes: ese nombre hace que Program cargue
            // los user-secrets (src/Api/Program.cs:23-26) *después* de los valores de UseSetting
            // de abajo, así que el secreto ConnectionStrings:QepDatabase de un developer ganaba
            // en silencio y estas pruebas corrían contra la base de desarrollo real — fallando
            // cuando estaba caída y escribiéndole cuando estaba arriba. Cualquier nombre fuera de
            // "Development" y "Local" mantiene la rama de auth real sin ese override. SDD-CT-14.
            builder.UseEnvironment("IntegrationTests");
            builder.UseSetting("Wms:InventoryEvents:StartAt", "2026-01-01T00:00:00+00:00");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fuera de Development y Testing la tienda exige sus dos secretos al arrancar (StoreOptionsValidator.cs:13, regla de la
            // tarea 7); valores de prueba, igual que los de R2.
            builder.UseSetting("Store:Storefront:SharedSecret", "test-storefront-shared-secret-0123456789");
            builder.UseSetting("Store:Turnstile:SecretKey", "test-turnstile-secret");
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
            builder.UseSetting("Registration:PublicTenantSignupEnabled", "true");
            builder.UseSetting("Authentication:Audience", Audience);
            builder.UseSetting("Authentication:TestSigningKey", SigningKeyBase64);
            // Siempre fijado, como en TenantModulesApiTests.QepApiFactory: vacío vale lo mismo que ausente.
            builder.UseSetting("Platform:OperatorTenantId", operatorTenantId?.ToString() ?? string.Empty);
        }
    }
}
