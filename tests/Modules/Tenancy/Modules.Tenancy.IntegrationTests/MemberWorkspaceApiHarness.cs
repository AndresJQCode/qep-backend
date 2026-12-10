using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Host con autenticación real (cookie, CSRF y caché de permisos del pod) para la creación de workspaces (spec 2026-12-02): el
/// stub no prueba membresía ni registra el middleware de CSRF (§ 8.4). Cada cliente manda su propia IP en
/// <see cref="TestIpHeader"/>, porque la política <c>credentials</c> da 10 por minuto por IP y <c>TestServer</c> no tiene IP: sin eso
/// todas las pruebas del host compartirían el cupo.
/// </summary>
internal static class MemberWorkspaceApiHarness
{
    public const string TestIpHeader = "X-Test-Ip";

    /// <summary>El tenant que el host declara como operador. No existe hasta que una prueba lo siembra.</summary>
    public static readonly Guid OperatorTenantId = Guid.Parse("01900000-0000-7000-8000-00000000f0e1");

    private const string Issuer = "https://accounts.google.com";
    private const string Audience = "test-audience";
    private static readonly byte[] SigningKeyBytes = RandomNumberGenerator.GetBytes(32);
    private static readonly string SigningKeyBase64 = Convert.ToBase64String(SigningKeyBytes);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string NewSlug(string prefix = "ws") => $"{prefix}-{Guid.NewGuid():N}"[..24];

    public static HttpClient NewClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var ip = RandomNumberGenerator.GetBytes(3);
        client.DefaultRequestHeaders.Add(TestIpHeader, $"10.{ip[0]}.{ip[1]}.{ip[2]}");
        return client;
    }

    /// <summary>Una persona con sesión viva y dueña de un tenant recién registrado.</summary>
    public static async Task<Person> RegisterAsync(WebApplicationFactory<Program> factory, string? ownerName = null)
    {
        var client = NewClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register-tenant")
        {
            Content = JsonContent.Create(new { displayName = "Origen", slug = NewSlug("origen"), ownerName }),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", IssueGoogleIdToken(Guid.NewGuid().ToString(), NewEmail()));
        request.Headers.Add("X-Qep-Client", "web");
        var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var registered = await response.Content.ReadFromJsonAsync<WorkspacePayload>(Ct);
        return new Person(client, registered!.OwnerUserId, registered.TenantId);
    }

    /// <summary>Otra persona, con sesión propia y membresía activa de ese rol en el tenant del dueño.</summary>
    public static async Task<Person> JoinAsync(WebApplicationFactory<Program> factory, Person owner, string role = "advisor")
    {
        var email = NewEmail();
        using var invite = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/{owner.TenantId}/memberships")
        {
            Content = JsonContent.Create(new { email, displayName = "Ana Invitada", roles = new[] { role } }),
        };
        invite.Headers.Add("X-Tenant-Id", owner.TenantId.ToString());
        invite.Headers.Add("X-Qep-Client", "web");
        Assert.Equal(HttpStatusCode.Created, (await owner.Client.SendAsync(invite, Ct)).StatusCode);

        var client = NewClient(factory);
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/session");
        login.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", IssueGoogleIdToken(Guid.NewGuid().ToString(), email));
        login.Headers.Add("X-Qep-Client", "web");
        var response = await client.SendAsync(login, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return new Person(client, session.GetProperty("userId").GetGuid(), owner.TenantId);
    }

    /// <summary>El interruptor por la columna, sin la consola: las pruebas de la creación no dependen de ella.</summary>
    public static async Task SetSwitchAsync(WebApplicationFactory<Program> factory, Guid tenantId, bool allowed)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var id = new TenantId(tenantId);
        var updated = await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Tenants
            .Where(tenant => tenant.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(tenant => tenant.AllowMemberWorkspaceCreation, allowed), Ct);
        Assert.Equal(1, updated);
    }

    /// <summary>Una persona con sesión real y membresía <c>admin</c> en el tenant operador, que siembra si falta.</summary>
    public static async Task<HttpClient> OperatorAsync(WebApplicationFactory<Program> factory)
    {
        var person = await RegisterAsync(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var operatorId = new TenantId(OperatorTenantId);
        var membershipId = MembershipId.New();
        if (!await dbContext.Tenants.AnyAsync(tenant => tenant.Id == operatorId, Ct))
        {
            dbContext.Tenants.Add(Tenant.Create(
                operatorId, NewSlug("operador"), "Operador", "es-CO", "America/Bogota", "dd/MM/yyyy", membershipId,
                DateTimeOffset.UtcNow));
        }

        dbContext.Memberships.Add(Membership.CreateActive(
            membershipId, person.UserId, operatorId, [Membership.AdminRole], Membership.RegistrationOrigin, DateTimeOffset.UtcNow));
        await dbContext.SaveChangesAsync(Ct);
        person.Client.DefaultRequestHeaders.Add("X-Tenant-Id", OperatorTenantId.ToString());
        return person.Client;
    }

    public static async Task<JsonElement> SessionTenantAsync(HttpClient client, Guid tenantId)
    {
        var session = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me", Ct);
        return Assert.Single(
            session.GetProperty("activeTenants").EnumerateArray(),
            tenant => tenant.GetProperty("tenantId").GetGuid() == tenantId);
    }

    private static string NewEmail() => $"workspace-{Guid.NewGuid():N}@example.com";

    private static string IssueGoogleIdToken(string subject, string email)
    {
        var now = DateTime.UtcNow;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: [new Claim("sub", subject), new Claim("email", email), new Claim("email_verified", "true")],
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(30),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(SigningKeyBytes), SecurityAlgorithms.HmacSha256)));
    }

    internal sealed record Person(HttpClient Client, Guid UserId, Guid TenantId);

    internal sealed record WorkspacePayload(Guid TenantId, Guid OwnerUserId);

    internal sealed class RealAuthFactory(string connectionString, bool grantDefaultModulesOnSignup = true)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Ni Development ni Local: auth real y sin user-secrets (ver RealAuthenticationApiTests.QepApiFactory).
            builder.UseEnvironment("IntegrationTests");
            builder.UseSetting("Wms:InventoryEvents:StartAt", "2026-01-01T00:00:00+00:00");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            builder.UseSetting("Store:Storefront:SharedSecret", "test-storefront-shared-secret-0123456789");
            builder.UseSetting("Store:Turnstile:SecretKey", "test-turnstile-secret");
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
            builder.UseSetting("Registration:PublicTenantSignupEnabled", "true");
            builder.UseSetting("Entitlements:GrantDefaultModulesOnSignup", grantDefaultModulesOnSignup ? "true" : "false");
            builder.UseSetting("Authentication:Audience", Audience);
            builder.UseSetting("Authentication:TestSigningKey", SigningKeyBase64);
            builder.UseSetting("Platform:OperatorTenantId", OperatorTenantId.ToString());
            builder.UseSetting("Valkey:Enabled", "false");
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, TestIpStartupFilter>());
        }
    }

    private sealed class TestIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[TestIpHeader], out var ip))
                {
                    context.Connection.RemoteIpAddress = ip;
                }

                return following(context);
            });
            next(app);
        };
    }
}
