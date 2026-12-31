using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Modules.Identity.Application;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Spec 989: a phone whose session was revoked gets no more pushes. Real authentication (the stub off): every phone is an
/// <see cref="HttpClient"/> with its own session cookie, it registers through the real <c>PUT …/me/devices</c> and the real processor asks
/// Identity about that session. Doubles only for the provider and the member's presence, as in the other push tests.
/// </summary>
public sealed class PushSessionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALogoutStopsThePushToItsPhoneAndKeepsTheOthers()
    {
        await using var rig = await Rig.StartAsync();
        var first = await rig.SignInAsync();
        var second = await rig.SignInAsync();
        await rig.RegisterAsync(first, Guid.NewGuid(), "token-a");
        await rig.RegisterAsync(second, Guid.NewGuid(), "token-b");

        await Rig.LogoutAsync(first);
        await rig.NoticeAsync(rig.MemberId, "Assigned");
        await rig.RunAsync();

        Assert.Equal(["token-b"], rig.Sender.Sent.Select(sent => sent.Token).ToArray());
    }

    // Spec 989: every way of revoking a session, with the notice already queued when it happens.
    [Theory]
    [InlineData("logout")]
    [InlineData("revoke_all")]
    [InlineData("row_deleted")]
    public async Task AQueuedNoticeDoesNotReachARevokedPhone(string revocation)
    {
        await using var rig = await Rig.StartAsync();
        var phone = await rig.SignInAsync();
        await rig.RegisterAsync(phone, Guid.NewGuid(), "token-a");
        await rig.NoticeAsync(rig.MemberId, "Assigned");

        switch (revocation)
        {
            case "logout":
                await Rig.LogoutAsync(phone);
                break;
            case "revoke_all":
                // What the password reset calls.
                await rig.RevokeAllSessionsAsync();
                break;
            default:
                // Like the cleanup of an orphan user: the row goes away.
                await rig.DeleteSessionRowsAsync();
                break;
        }

        await rig.RunAsync();

        Assert.Empty(rig.Sender.Sent);
        Assert.Equal(("Skipped", "session_revoked"), Assert.Single(await rig.DeliveriesAsync()));
    }

    // The suspension in another company revokes every session of the user, so this company's membership gate does not catch it.
    [Fact]
    public async Task ASuspensionInAnotherCompanyStopsThePhone()
    {
        await using var rig = await Rig.StartAsync();
        var phone = await rig.SignInAsync();
        await rig.RegisterAsync(phone, Guid.NewGuid(), "token-a");

        await InsertOutboxAsync(
            rig.ConnectionString, "tenancy.membership-suspended.v1", JsonSerializer.Serialize(new { userId = rig.UserId }));
        await Rig.WaitForSignOutAsync(phone);
        await rig.NoticeAsync(rig.MemberId, "Assigned");
        await rig.RunAsync();

        Assert.Equal("Active", await rig.ScalarAsync<string>($"SELECT state FROM tenancy.memberships WHERE id = '{rig.MemberId}'"));
        Assert.Empty(rig.Sender.Sent);
        Assert.Equal(("Skipped", "session_revoked"), Assert.Single(await rig.DeliveriesAsync()));
    }

    [Fact]
    public async Task ANewLoginOnTheSamePhoneOutlivesTheOldSession()
    {
        await using var rig = await Rig.StartAsync();
        var first = await rig.SignInAsync();
        var second = await rig.SignInAsync();
        var installation = Guid.NewGuid();
        await rig.RegisterAsync(first, installation, "token-a");
        await rig.RegisterAsync(second, installation, "token-a");

        await Rig.LogoutAsync(first);
        await rig.NoticeAsync(rig.MemberId, "Assigned");
        await rig.RunAsync();

        Assert.Equal("token-a", Assert.Single(rig.Sender.Sent).Token);

        await Rig.LogoutAsync(second);
        await rig.NoticeAsync(rig.MemberId, "Assigned");
        await rig.RunAsync();

        Assert.Single(rig.Sender.Sent);
    }

    // Only a revocation cuts the pushes: an operator who does not open the app for a week keeps receiving.
    [Fact]
    public async Task AnExpiredSessionKeepsReceiving()
    {
        await using var rig = await Rig.StartAsync();
        var phone = await rig.SignInAsync();
        await rig.RegisterAsync(phone, Guid.NewGuid(), "token-a");
        await rig.ExpireSessionsAsync();

        await rig.NoticeAsync(rig.MemberId, "Assigned");
        await rig.RunAsync();

        Assert.Equal("token-a", Assert.Single(rig.Sender.Sent).Token);
    }

    [Fact]
    public async Task APhoneRegisteredBeforeTheLinkKeepsReceivingUntilItRegistersAgain()
    {
        await using var rig = await Rig.StartAsync();
        await rig.SignInAsync();
        var installation = await rig.AddDeviceAsync(rig.MemberId, "token-a");
        await rig.RevokeAllSessionsAsync();

        await rig.NoticeAsync(rig.MemberId, "Assigned");
        await rig.RunAsync();

        Assert.Equal("token-a", Assert.Single(rig.Sender.Sent).Token);

        var phone = await rig.SignInAsync();
        await rig.RegisterAsync(phone, installation, "token-a");
        await Rig.LogoutAsync(phone);
        await rig.NoticeAsync(rig.MemberId, "Assigned");
        await rig.RunAsync();

        Assert.Single(rig.Sender.Sent);
    }

    /// <summary>The owner of a tenant with <c>wms</c> on, signing in from as many phones as a test needs.</summary>
    private sealed class Rig : PushRig
    {
        private const string Issuer = "https://accounts.google.com";
        private const string Audience = "test-audience";

        private readonly byte[] _signingKey;
        private readonly string _subject;
        private readonly string _email;
        private HttpClient? _registered;

        private Rig(
            PostgreSqlContainer database,
            NotificationsApiFactory factory,
            Guid tenantId,
            FakePushSender sender,
            FakePresence presence,
            byte[] signingKey,
            string subject,
            string email,
            Guid userId,
            Guid memberId,
            HttpClient registered)
            : base(database, factory, tenantId, sender, presence)
        {
            _signingKey = signingKey;
            _subject = subject;
            _email = email;
            _registered = registered;
            UserId = userId;
            MemberId = memberId;
        }

        public Guid UserId { get; }

        /// <summary>The owner's membership in this tenant.</summary>
        public Guid MemberId { get; }

        public static async Task<Rig> StartAsync()
        {
            var database = await StartDatabaseAsync();
            var sender = new FakePushSender();
            var presence = new FakePresence();
            var signingKey = RandomNumberGenerator.GetBytes(32);
            var factory = new NotificationsApiFactory(
                database.GetConnectionString(),
                settings: new Dictionary<string, string>
                {
                    ["Authentication:UseDevelopmentStub"] = "false",
                    ["Authentication:Audience"] = Audience,
                    ["Authentication:TestSigningKey"] = Convert.ToBase64String(signingKey),
                    ["Registration:PublicTenantSignupEnabled"] = "true",
                    ["Notifications:Push:Provider"] = "log",
                },
                configureServices: services => UseDoubles(services, sender, presence));

            var subject = Guid.NewGuid().ToString();
            var email = $"owner-{Guid.NewGuid():N}@example.com";
            var client = NewClient(factory);
            using var response = await SendWithBearerAsync(
                client,
                "/api/v1/auth/register-tenant",
                IssueGoogleIdToken(signingKey, subject, email),
                JsonContent.Create(new
                {
                    displayName = "Push Session Org",
                    slug = $"org-{Guid.NewGuid():N}"[..12],
                    defaultCulture = "es-CO",
                    timeZone = "America/Bogota",
                    dateFormat = "yyyy-MM-dd",
                }));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var registered = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            var tenantId = registered.GetProperty("tenantId").GetGuid();
            var userId = registered.GetProperty("ownerUserId").GetGuid();
            client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());

            var memberId = await MemberIdOfAsync(database.GetConnectionString(), tenantId, userId);
            var rig = new Rig(database, factory, tenantId, sender, presence, signingKey, subject, email, userId, memberId, client);
            // A tenant that registered has rows in tenant_modules, and wms is not a default module: the gate sees it off until it is on.
            await rig.ExecuteAsync(
                $"""
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES ('{tenantId}', 'wms', now(), 'seed') ON CONFLICT (tenant_id, module_key) DO NOTHING
                """);
            return rig;
        }

        /// <summary>A phone with a session of its own: the first call hands out the one the registration opened.</summary>
        public async Task<HttpClient> SignInAsync()
        {
            if (_registered is { } first)
            {
                _registered = null;
                return first;
            }

            var client = NewClient(Factory);
            client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantId.ToString());
            using var response = await SendWithBearerAsync(
                client, "/api/v1/auth/session", IssueGoogleIdToken(_signingKey, _subject, _email), content: null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return client;
        }

        public async Task RegisterAsync(HttpClient phone, Guid installationId, string token)
        {
            using var response = await phone.PutAsJsonAsync(
                $"/api/v1/tenants/{TenantId}/me/devices/{installationId}", new { platform = "android", token }, Ct);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        public static async Task LogoutAsync(HttpClient phone)
        {
            using var response = await phone.PostAsync(new Uri("/api/v1/auth/logout", UriKind.Relative), content: null, Ct);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            using var me = await phone.GetAsync(new Uri("/api/v1/auth/me", UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        }

        public async Task RevokeAllSessionsAsync()
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISessionService>().RevokeAllForUserAsync(UserId, "password_reset", Ct);
        }

        public Task DeleteSessionRowsAsync() => ExecuteAsync($"DELETE FROM identity.sessions WHERE user_id = '{UserId}'");

        /// <summary>Past both limits, absolute and idle, without revoking.</summary>
        public Task ExpireSessionsAsync() => ExecuteAsync(
            $"""
            UPDATE identity.sessions SET expires_at = now() - interval '1 day', last_seen_at = now() - interval '40 days'
            WHERE user_id = '{UserId}'
            """);

        /// <summary>Until the revocation worker, which runs on its own, has ended the session of <paramref name="phone"/>.</summary>
        public static async Task WaitForSignOutAsync(HttpClient phone)
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < deadline)
            {
                using var me = await phone.GetAsync(new Uri("/api/v1/auth/me", UriKind.Relative), Ct);
                if (me.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return;
                }

                await Task.Delay(500, Ct);
            }

            Assert.Fail("The session was not revoked within 30 seconds.");
        }

        public async Task<List<(string Status, string? SkipReason)>> DeliveriesAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                "SELECT status, skip_reason FROM notifications.push_deliveries ORDER BY created_at, id", connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            var rows = new List<(string Status, string? SkipReason)>();
            while (await reader.ReadAsync(Ct))
            {
                rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
            }

            return rows;
        }

        private static HttpClient NewClient(NotificationsApiFactory factory)
        {
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
            client.DefaultRequestHeaders.Add("X-Qep-Client", "web");
            return client;
        }

        private static async Task<HttpResponseMessage> SendWithBearerAsync(
            HttpClient client, string path, string idToken, HttpContent? content)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);
            return await client.SendAsync(request, Ct);
        }

        // A JWT shaped like Google's, signed with Authentication:TestSigningKey (copy of MessagingApiHarness.IssueGoogleIdToken: each
        // test assembly has its own).
        private static string IssueGoogleIdToken(byte[] signingKey, string subject, string email)
        {
            var credentials = new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256);
            var now = DateTime.UtcNow;
            var token = new JwtSecurityToken(
                issuer: Issuer,
                audience: Audience,
                claims: [new Claim("sub", subject), new Claim("email", email), new Claim("email_verified", "true")],
                notBefore: now.AddMinutes(-1),
                expires: now.AddMinutes(30),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }
}
