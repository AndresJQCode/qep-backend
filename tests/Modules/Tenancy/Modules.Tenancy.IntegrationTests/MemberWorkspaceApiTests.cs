using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;
using static Modules.Tenancy.IntegrationTests.MemberWorkspaceApiHarness;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>Crear un workspace desde una sesión activa (spec 2026-12-02), con autenticación real.</summary>
// OwnTenancyHost y no el pool: la auth real y el operador son otra fábrica, y un par del pool tiene un solo host.
public sealed class MemberWorkspaceApiTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private RealAuthFactory Factory() => host.Factory(connectionString => new RealAuthFactory(connectionString));

    // § 4.2: la pista del menú llega a todo miembro, también a quien no puede leer /settings, y es de cada tenant.
    [Fact]
    public async Task TheSessionSaysPerTenantWhetherTheMemberCanCreateWorkspaces()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        var member = await JoinAsync(factory, owner);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE tenancy.memberships SET roles = '{{cashier}}' WHERE tenant_id = {owner.TenantId} AND user_id = {member.UserId}",
                Ct);
        }

        Assert.False((await SessionTenantAsync(member.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());

        await SetSwitchAsync(factory, owner.TenantId, allowed: true);

        Assert.True((await SessionTenantAsync(member.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());
        Assert.True((await SessionTenantAsync(owner.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());
    }

    // DO-1, DO-2 y § 8.1: un asesor crea, queda dueño y la misma sesión lo ve enseguida, con permisos.
    [Fact]
    public async Task AnAdvisorCreatesAWorkspaceAndTheSameSessionSeesItAtOnce()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        var member = await JoinAsync(factory, owner);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        var before = await SnapshotAsync(factory, owner.TenantId);
        var slug = NewSlug();

        var response = await PostAsync(member.Client, owner.TenantId, new { displayName = "Mi Tienda", slug });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<WorkspacePayload>(Ct))!;
        Assert.Equal(member.UserId, created.OwnerUserId);
        Assert.NotEqual(owner.TenantId, created.TenantId);
        Assert.Equal($"/api/v1/tenants/{created.TenantId}/settings", response.Headers.Location?.ToString());
        Assert.False(response.Headers.Contains("Set-Cookie"));

        var session = await SessionTenantAsync(member.Client, created.TenantId);
        Assert.Equal("Mi Tienda", session.GetProperty("displayName").GetString());
        Assert.Equal("admin", Assert.Single(session.GetProperty("roles").EnumerateArray()).GetProperty("role").GetString());
        Assert.False(session.GetProperty("canCreateWorkspaces").GetBoolean());
        Assert.Equal(
            ("CO", "COP", "America/Bogota"),
            (session.GetProperty("country").GetString(), session.GetProperty("defaultCurrency").GetString(),
                session.GetProperty("timeZone").GetString()));
        var permissions = await AuthorizationAsync(member.Client, created.TenantId);
        Assert.Equal(HttpStatusCode.OK, permissions.StatusCode);
        Assert.Contains("tenancy.settings.update", await permissions.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        Assert.Equal(
            ["catalog", "companies", "customers", "orders", "quotations", "reporting", "shopify"],
            await ModuleKeysAsync(dbContext, created.TenantId));
        // § 7: las dos filas, con origen, nuevo y actor.
        Assert.Equal(
            [
                $"tenancy.tenant.registered|{created.TenantId}|{created.TenantId}|{member.UserId}|[]",
                $"tenancy.workspace.created|{owner.TenantId}|{created.TenantId}|{member.UserId}|[]",
            ],
            await AuditOfAsync(dbContext, created.TenantId));
        Assert.Equal(before, await SnapshotAsync(factory, owner.TenantId));
    }

    [Fact]
    public async Task WithDefaultModulesOffTheWorkspaceHasNone()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new RealAuthFactory(database.GetConnectionString(), grantDefaultModulesOnSignup: false);
        var owner = await RegisterAsync(factory);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);

        var response = await PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<WorkspacePayload>(Ct))!;
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Empty(await ModuleKeysAsync(scope.ServiceProvider.GetRequiredService<TenancyDbContext>(), created.TenantId));
    }

    [Fact]
    public async Task WithTheSwitchOffNotEvenTheOwnerCreatesOne()
    {
        var owner = await RegisterAsync(Factory());

        await AssertProblemAsync(
            await PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() }),
            HttpStatusCode.Forbidden, "tenancy.workspace_creation.disabled");
    }

    // § 2.2, punto 4, y § 8.5: sin claim de tenant es 403 y no 500, y un tenant ajeno no se distingue de uno que no existe.
    [Fact]
    public async Task ATenantThatIsNotTheActiveOneIsForbiddenTheSameWay()
    {
        var factory = Factory();
        var person = await RegisterAsync(factory);
        var other = await RegisterAsync(factory);
        await SetSwitchAsync(factory, person.TenantId, allowed: true);
        await SetSwitchAsync(factory, other.TenantId, allowed: true);
        var body = new { displayName = "Mi Tienda", slug = NewSlug() };
        var missing = Guid.CreateVersion7();

        var bodies = new List<string>();
        foreach (var (route, header) in new (Guid, Guid?)[]
        {
            (person.TenantId, null),
            (other.TenantId, person.TenantId),
            (person.TenantId, other.TenantId),
            (other.TenantId, other.TenantId),
            (missing, missing),
        })
        {
            var response = await PostAsync(person.Client, route, body, header, sendHeader: header is not null);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            bodies.Add($"{problem.GetProperty("code")}|{problem.GetProperty("title")}|{problem.GetProperty("detail")}");
        }

        Assert.StartsWith("authorization.denied|", Assert.Single(bodies.Distinct()), StringComparison.Ordinal);
    }

    // § 8.2: la suspensión por SQL no sube la versión de acceso, así que la caché de permisos sigue tibia; manda la relectura.
    [Fact]
    public async Task ASuspendedMemberIsForbiddenEvenWithAWarmPermissionCache()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        var member = await JoinAsync(factory, owner);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        Assert.Equal(HttpStatusCode.OK, (await AuthorizationAsync(member.Client, owner.TenantId)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
                $"UPDATE tenancy.memberships SET state = 'Suspended' WHERE tenant_id = {owner.TenantId} AND user_id = {member.UserId}",
                Ct);
        }

        Assert.Equal(HttpStatusCode.OK, (await AuthorizationAsync(member.Client, owner.TenantId)).StatusCode);
        await AssertProblemAsync(
            await PostAsync(member.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() }),
            HttpStatusCode.Forbidden, "authorization.denied");
    }

    // Un origen inactivo: con la caché tibia lo corta la relectura; fría, falta el claim de tenant. El mismo 403 en los dos.
    [Fact]
    public async Task AnInactiveOriginTenantIsForbiddenWithAWarmOrAColdPermissionCache()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        Assert.Equal(HttpStatusCode.OK, (await AuthorizationAsync(owner.Client, owner.TenantId)).StatusCode);
        var body = new { displayName = "Mi Tienda", slug = NewSlug() };
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database.ExecuteSqlAsync(
            $"UPDATE tenancy.tenants SET status = 'Suspended' WHERE id = {owner.TenantId}", Ct);

        Assert.Equal(HttpStatusCode.OK, (await AuthorizationAsync(owner.Client, owner.TenantId)).StatusCode);
        await AssertProblemAsync(
            await PostAsync(owner.Client, owner.TenantId, body), HttpStatusCode.Forbidden, "authorization.denied");

        await scope.ServiceProvider.GetRequiredService<ITenantAccessVersion>().BumpAsync(owner.TenantId, Ct);
        await AssertProblemAsync(
            await PostAsync(owner.Client, owner.TenantId, body), HttpStatusCode.Forbidden, "authorization.denied");
    }

    [Fact]
    public async Task ItNeedsTheCsrfHeaderAndASession()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        var body = new { displayName = "Mi Tienda", slug = NewSlug() };

        Assert.Equal(
            HttpStatusCode.Forbidden, (await PostAsync(owner.Client, owner.TenantId, body, csrf: false)).StatusCode);
        using var anonymous = NewClient(factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(anonymous, owner.TenantId, body)).StatusCode);
    }

    [Fact]
    public async Task EachInvalidBodyAnswersItsCode()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        var slug = NewSlug();

        var empty = await PostAsync(owner.Client, owner.TenantId, new { });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        var problem = await empty.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.Equal(
            ["DisplayName"],
            problem.GetProperty("errors").EnumerateObject().Select(error => error.Name).Order(StringComparer.Ordinal));

        foreach (var (body, code) in new (object, string)[]
        {
            (new { displayName = "Mi Tienda", slug = "a!" }, "tenancy.slug.invalid"),
            (new { displayName = "Mi Tienda", slug = "admin" }, "tenancy.slug.reserved"),
            (new { displayName = "M", slug }, "tenancy.settings.display_name.invalid"),
            (new { displayName = "Mi Tienda", slug, timeZone = "Marte/Olimpo" }, "tenancy.settings.time_zone.invalid"),
            (new { displayName = "Mi Tienda", slug, language = "en-US" }, "tenancy.settings.language.invalid"),
            (new { displayName = "Mi Tienda", slug = await SlugOfAsync(factory, owner.TenantId) }, "tenancy.slug.taken"),
        })
        {
            await AssertProblemAsync(await PostAsync(owner.Client, owner.TenantId, body), HttpStatusCode.UnprocessableEntity, code);
        }
    }

    // § 6.1: el doble clic y las dos pestañas reciben el mismo workspace.
    [Fact]
    public async Task TwoEqualRequestsAtOnceCreateOneWorkspace()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        var body = new { displayName = "Mi Tienda", slug = NewSlug() };

        var responses = await Task.WhenAll(
            PostAsync(owner.Client, owner.TenantId, body), PostAsync(owner.Client, owner.TenantId, body));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var ids = new List<Guid>();
        foreach (var response in responses)
        {
            ids.Add((await response.Content.ReadFromJsonAsync<WorkspacePayload>(Ct))!.TenantId);
        }

        var created = Assert.Single(ids.Distinct());
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        Assert.Equal(2, await dbContext.Memberships.CountAsync(membership => membership.UserId == owner.UserId, Ct));
        Assert.Equal(2, (await AuditOfAsync(dbContext, created)).Count);
    }

    // Spec 2026-12-08: sin slug se genera del nombre, y el owner del workspace conserva el nombre que tiene en el origen.
    [Fact]
    public async Task AWorkspaceWithoutSlugGetsOneFromItsNameAndTheOwnerKeepsTheOriginName()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory, "Ana Origen");
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);

        var response = await PostAsync(owner.Client, owner.TenantId, new { displayName = "Bodega Norte" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<WorkspacePayload>(Ct))!;
        Assert.Equal("bodega-norte", await SlugOfAsync(factory, created.TenantId));
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(
            "Ana Origen",
            await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
                .SqlQuery<string>($"""
                    SELECT display_name AS "Value" FROM tenancy.memberships
                    WHERE tenant_id = {created.TenantId} AND user_id = {owner.UserId}
                    """)
                .SingleAsync(Ct));
    }

    // Sin slug, el doble clic se reconoce por la persona y el nombre.
    [Fact]
    public async Task TwoEqualRequestsWithoutSlugAtOnceCreateOneWorkspace()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        var body = new { displayName = "Tienda Doble" };

        var responses = await Task.WhenAll(
            PostAsync(owner.Client, owner.TenantId, body), PostAsync(owner.Client, owner.TenantId, body));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var ids = new List<Guid>();
        foreach (var response in responses)
        {
            ids.Add((await response.Content.ReadFromJsonAsync<WorkspacePayload>(Ct))!.TenantId);
        }

        var created = Assert.Single(ids.Distinct());
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        Assert.Equal(2, await dbContext.Memberships.CountAsync(membership => membership.UserId == owner.UserId, Ct));
        Assert.Equal(2, (await AuditOfAsync(dbContext, created)).Count);
    }

    // El reintento corre dentro de la transacción del candado: el guardado que pierde el slug vuelve a su savepoint.
    [Fact]
    public async Task TwoPeopleRacingForTheSameGeneratedSlugBothGetAWorkspace()
    {
        var race = new SlugRace();
        await using var database = await StartDatabaseAsync();
        // Host propio: reemplaza las sugerencias.
        using var factory = new RealAuthFactory(database.GetConnectionString());
        using var raced = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(race.Install));
        var one = await RegisterAsync(raced);
        var other = await RegisterAsync(raced);
        await SetSwitchAsync(raced, one.TenantId, allowed: true);
        await SetSwitchAsync(raced, other.TenantId, allowed: true);
        var body = new { displayName = "Carrera Tienda" };

        var responses = await Task.WhenAll(
            PostAsync(one.Client, one.TenantId, body), PostAsync(other.Client, other.TenantId, body));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        await using var scope = raced.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        Assert.Equal(
            ["carrera-tienda", "carrera-tienda-2"],
            await dbContext.Database
                .SqlQuery<string>($"SELECT slug AS \"Value\" FROM tenancy.tenants WHERE display_name = {body.displayName} ORDER BY slug")
                .ToListAsync(Ct));
        Assert.True(race.Calls >= 3, $"Only {race.Calls} suggestions: nobody retried.");
    }

    // El candado es por persona: contra otra decide IX_tenants_slug, y quien pierde no deja nada.
    [Fact]
    public async Task TwoPeopleRacingForTheSameSlugLeaveOneWorkspace()
    {
        var factory = Factory();
        var one = await RegisterAsync(factory);
        var other = await RegisterAsync(factory);
        await SetSwitchAsync(factory, one.TenantId, allowed: true);
        await SetSwitchAsync(factory, other.TenantId, allowed: true);
        var body = new { displayName = "Mi Tienda", slug = NewSlug() };

        var responses = await Task.WhenAll(
            PostAsync(one.Client, one.TenantId, body), PostAsync(other.Client, other.TenantId, body));

        var loser = responses[0].StatusCode == HttpStatusCode.Created ? 1 : 0;
        Assert.Equal(HttpStatusCode.Created, responses[1 - loser].StatusCode);
        await AssertProblemAsync(responses[loser], HttpStatusCode.UnprocessableEntity, "tenancy.slug.taken");
        var loserId = loser == 1 ? other.UserId : one.UserId;
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        Assert.Equal(1, await dbContext.Tenants.CountAsync(tenant => tenant.Slug == body.slug, Ct));
        Assert.Equal(1, await dbContext.Memberships.CountAsync(membership => membership.UserId == loserId, Ct));
        // Sólo la fila del registro de su tenant de origen: ni la de «registered» ni la de «created» del que perdió.
        Assert.Equal(
            ["tenancy.tenant.registered"],
            await dbContext.Database.SqlQuery<string>($"""
                SELECT action AS "Value" FROM audit.entries
                WHERE actor_id = {loserId} AND action IN ('tenancy.tenant.registered', 'tenancy.workspace.created')
                """).ToListAsync(Ct));
    }

    // D-6: el candado por persona hace exacto el tope. Con 4 de 5, dos pedidos distintos a la vez: entra uno.
    [Fact]
    public async Task TwoDifferentRequestsAtOnceDoNotPassTheDailyLimit()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        // El del registro y estos tres son los cuatro.
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(
                HttpStatusCode.Created,
                (await PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() })).StatusCode);
        }

        var responses = await Task.WhenAll(
            PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() }),
            PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() }));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        await AssertProblemAsync(
            Assert.Single(responses, response => response.StatusCode != HttpStatusCode.Created),
            HttpStatusCode.TooManyRequests, "tenancy.workspace_creation.limit_reached");
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(5, await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Memberships
            .CountAsync(membership => membership.UserId == owner.UserId, Ct));
    }

    // D-6: el tenant del registro es el primero de los cinco.
    [Fact]
    public async Task TheSixthWorkspaceInADayIsRateLimitedWithRetryAfter()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        await SetSwitchAsync(factory, owner.TenantId, allowed: true);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(
                HttpStatusCode.Created,
                (await PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() })).StatusCode);
        }

        var rejected = await PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() });

        await AssertProblemAsync(rejected, HttpStatusCode.TooManyRequests, "tenancy.workspace_creation.limit_reached");
        Assert.InRange(rejected.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromHours(23), TimeSpan.FromHours(24));
    }

    // § 6.3: la política credentials, 10 por minuto por IP en esta ruta, antes de autenticar.
    [Fact]
    public async Task TheEleventhAttemptInAMinuteFromOneIpIsRejected()
    {
        using var anonymous = NewClient(Factory());
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            statuses.Add((await PostAsync(anonymous, Guid.CreateVersion7(), new { })).StatusCode);
        }

        Assert.Equal(10, statuses.Count(status => status == HttpStatusCode.Unauthorized));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    // § 4.3, de punta a punta: el operador lo enciende y lo apaga, y el miembro lo ve en su siguiente request.
    [Fact]
    public async Task TheOperatorTurnsItOnAndOffFromTheConsole()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        var operatorClient = await OperatorAsync(factory);
        var version = (await DetailAsync(operatorClient, owner.TenantId)).GetProperty("version").GetInt64();

        var on = await ChangeSwitchAsync(operatorClient, owner.TenantId, "active", "contract", "Contrato firmado");

        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        var detail = await on.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var workspaceCreation = detail.GetProperty("workspaceCreation");
        Assert.Equal(
            ("active", "contract"),
            (workspaceCreation.GetProperty("status").GetString(), workspaceCreation.GetProperty("lastReason").GetString()));
        Assert.Equal(JsonValueKind.String, workspaceCreation.GetProperty("since").ValueKind);
        Assert.Equal(version, detail.GetProperty("version").GetInt64());
        Assert.True((await SessionTenantAsync(owner.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());
        Assert.Equal(
            HttpStatusCode.Created,
            (await PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() })).StatusCode);

        Assert.Equal(
            HttpStatusCode.OK, (await ChangeSwitchAsync(operatorClient, owner.TenantId, "inactive", "nonpayment", null)).StatusCode);

        Assert.False((await SessionTenantAsync(owner.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());
        await AssertProblemAsync(
            await PostAsync(owner.Client, owner.TenantId, new { displayName = "Mi Tienda", slug = NewSlug() }),
            HttpStatusCode.Forbidden, "tenancy.workspace_creation.disabled");

        var history = await operatorClient.GetFromJsonAsync<JsonElement>(OperatorUrl($"{owner.TenantId}/history"), Ct);
        Assert.Equal(
            ["workspaces|nonpayment|active->inactive", "workspaces|contract|inactive->active"],
            history.GetProperty("items").EnumerateArray().Select(batch =>
            {
                var change = Assert.Single(batch.GetProperty("changes").EnumerateArray());
                Assert.Equal(JsonValueKind.Null, change.GetProperty("moduleKey").ValueKind);
                Assert.Equal(JsonValueKind.Null, change.GetProperty("providerKey").ValueKind);
                return $"{batch.GetProperty("kind")}|{batch.GetProperty("reason")}|{change.GetProperty("fromStatus")}->{change.GetProperty("toStatus")}";
            }));
        var filtered = await operatorClient.GetFromJsonAsync<JsonElement>(
            OperatorUrl($"{owner.TenantId}/history?module=catalog"), Ct);
        Assert.Equal(0, filtered.GetProperty("total").GetInt32());

        await using var scope = factory.Services.CreateAsyncScope();
        var audit = await AuditOfAsync(scope.ServiceProvider.GetRequiredService<TenancyDbContext>(), owner.TenantId);
        Assert.Contains(audit, row => row.StartsWith("tenancy.workspace_creation.enabled|", StringComparison.Ordinal)
            && row.Contains("workspace_creation:inactive->active", StringComparison.Ordinal)
            && row.Contains("reason:contract", StringComparison.Ordinal));
        Assert.Contains(audit, row => row.StartsWith("tenancy.workspace_creation.disabled|", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheConsoleRejectsWhatTheContractForbids()
    {
        var factory = Factory();
        var owner = await RegisterAsync(factory);
        var operatorClient = await OperatorAsync(factory);

        var untouched = (await DetailAsync(operatorClient, owner.TenantId)).GetProperty("workspaceCreation");
        Assert.Equal("""{"status":"inactive","since":null,"lastReason":null}""", untouched.GetRawText());
        await AssertProblemAsync(
            await ChangeSwitchAsync(operatorClient, owner.TenantId, "inactive", "cancellation", null),
            HttpStatusCode.UnprocessableEntity, "tenancy.workspace_creation.no_changes");
        await AssertProblemAsync(
            await ChangeSwitchAsync(operatorClient, owner.TenantId, "active", "nonpayment", null),
            HttpStatusCode.UnprocessableEntity, "tenancy.workspace_creation.reason_not_allowed");
        await AssertProblemAsync(
            await ChangeSwitchAsync(operatorClient, owner.TenantId, "on", "contract", null),
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        await AssertProblemAsync(
            await ChangeSwitchAsync(operatorClient, Guid.CreateVersion7(), "active", "contract", null),
            HttpStatusCode.NotFound, "tenancy.tenant.not_found");

        // El admin del propio tenant no es operador: ni desde su tenant ni nombrando el del operador.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await ChangeSwitchAsync(owner.Client, owner.TenantId, "active", "contract", null, owner.TenantId)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await ChangeSwitchAsync(owner.Client, owner.TenantId, "active", "contract", null)).StatusCode);
        Assert.False((await SessionTenantAsync(owner.Client, owner.TenantId)).GetProperty("canCreateWorkspaces").GetBoolean());
    }

    // § 5: un pod viejo inserta tenants sin nombrar la columna.
    [Fact]
    public async Task ATenantInsertedWithoutTheColumnIsOff()
    {
        var factory = Factory();
        var tenantId = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO tenancy.tenants (
                id, slug, status, display_name, default_culture, time_zone, date_format,
                owner_membership_id, version, created_at, updated_at)
            VALUES (
                {tenantId}, {NewSlug("viejo")}, 'Active', 'Pod viejo', 'es-CO', 'America/Bogota', 'yyyy-MM-dd',
                {Guid.CreateVersion7()}, 1, now(), now())
            """,
            Ct);

        Assert.False(await dbContext.Database
            .SqlQuery<bool>($"SELECT allow_member_workspace_creation AS \"Value\" FROM tenancy.tenants WHERE id = {tenantId}")
            .SingleAsync(Ct));
    }

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client, Guid originTenantId, object body, Guid? tenantHeader = null, bool sendHeader = true, bool csrf = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tenants/{originTenantId}/workspaces")
        {
            Content = JsonContent.Create(body),
        };
        if (sendHeader)
        {
            request.Headers.Add("X-Tenant-Id", (tenantHeader ?? originTenantId).ToString());
        }

        if (csrf)
        {
            request.Headers.Add("X-Qep-Client", "web");
        }

        return await client.SendAsync(request, Ct);
    }

    private static string OperatorUrl(string path) => $"/api/v1/tenants/{OperatorTenantId}/operator/tenants/{path}";

    private static async Task<JsonElement> DetailAsync(HttpClient operatorClient, Guid tenantId) =>
        await operatorClient.GetFromJsonAsync<JsonElement>(OperatorUrl(tenantId.ToString()), Ct);

    private static async Task<HttpResponseMessage> ChangeSwitchAsync(
        HttpClient client, Guid targetTenantId, string status, string reason, string? note, Guid? actingTenantId = null)
    {
        var acting = actingTenantId ?? OperatorTenantId;
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/v1/tenants/{acting}/operator/tenants/{targetTenantId}/workspace-creation/changes")
        {
            Content = JsonContent.Create(new { status, reason, note }),
        };
        if (!client.DefaultRequestHeaders.Contains("X-Tenant-Id"))
        {
            request.Headers.Add("X-Tenant-Id", acting.ToString());
        }

        request.Headers.Add("X-Qep-Client", "web");
        return await client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> AuthorizationAsync(HttpClient client, Guid tenantId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/tenants/{tenantId}/authorization/me");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString());
        return await client.SendAsync(request, Ct);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((status, code), (response.StatusCode, problem.GetProperty("code").GetString()));
    }

    private static Task<List<string>> ModuleKeysAsync(TenancyDbContext dbContext, Guid tenantId) =>
        dbContext.Database
            .SqlQuery<string>($"SELECT module_key AS \"Value\" FROM tenancy.tenant_modules WHERE tenant_id = {tenantId} ORDER BY 1")
            .ToListAsync(Ct);

    /// <summary>Las filas de auditoría sobre ese tenant: acción, tenant de la fila, recurso, actor y campos.</summary>
    private static Task<List<string>> AuditOfAsync(TenancyDbContext dbContext, Guid resourceTenantId) =>
        dbContext.Database
            .SqlQuery<string>($"""
                SELECT action || '|' || tenant_id || '|' || resource_id || '|' || actor_id || '|' || changed_fields::text AS "Value"
                FROM audit.entries
                WHERE resource_type = 'tenant' AND resource_id = {resourceTenantId.ToString()}
                ORDER BY action
                """)
            .ToListAsync(Ct);

    private static async Task<string> SlugOfAsync(RealAuthFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<string>($"SELECT slug AS \"Value\" FROM tenancy.tenants WHERE id = {tenantId}")
            .SingleAsync(Ct);
    }

    /// <summary>Lo que no puede cambiar en el tenant de origen: versión, miembros, módulos y roles.</summary>
    private static async Task<string> SnapshotAsync(RealAuthFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TenancyDbContext>().Database
            .SqlQuery<string>($"""
                SELECT concat_ws('|',
                    (SELECT version || ':' || updated_at FROM tenancy.tenants WHERE id = {tenantId}),
                    (SELECT string_agg(id || ':' || version || ':' || state, ',' ORDER BY id) FROM tenancy.memberships WHERE tenant_id = {tenantId}),
                    (SELECT string_agg(module_key || ':' || status, ',' ORDER BY module_key) FROM tenancy.tenant_modules WHERE tenant_id = {tenantId}),
                    (SELECT string_agg(id::text, ',' ORDER BY id) FROM "authorization".roles WHERE tenant_id = {tenantId})) AS "Value"
                """)
            .SingleAsync(Ct);
    }
}
