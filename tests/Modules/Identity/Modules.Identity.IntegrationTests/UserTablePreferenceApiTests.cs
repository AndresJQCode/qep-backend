using Qep.Testing;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Identity.Domain;
using Modules.Identity.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using static Modules.Identity.IntegrationTests.PasswordAuthApiHarness;

namespace Modules.Identity.IntegrationTests;

/// <summary>
/// Spec 2026-12-02 (preferencias de tabla): <c>GET</c>/<c>PUT</c>/<c>DELETE /api/v1/auth/preferences/tables/{table}</c>.
///
/// <para>Las pruebas con el stub de desarrollo comparten una base y un host por clase (un fixture); cada prueba usa su propio
/// usuario y tenant, así que no se pisan. Por el stub, sin <c>X-Tenant-Id</c> la respuesta es <c>401</c>: el <c>403</c>
/// del endpoint sólo se alcanza con la sesión real, y ahí lo cubren las últimas pruebas.</para>
/// </summary>
public sealed class UserTablePreferenceApiTests(UserTablePreferenceApiTests.SharedHost host)
    : IClassFixture<UserTablePreferenceApiTests.SharedHost>
{
    private const string Route = "/api/v1/auth/preferences/tables/orders";
    private const string ThemeRoute = "/api/v1/auth/preferences";
    private const string TableInvalid = "identity.preference.table.invalid";
    private const string ColumnsInvalid = "identity.preference.columns.invalid";
    private const string Password = "correct horse battery";

    private static readonly object[] Sample =
    [
        new { id = "client", visible = true },
        new { id = "date", visible = false },
        new { id = "total", visible = true },
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Column(string Id, bool Visible);

    private sealed record Body(List<Column>? Columns);

    private static object Columns(params (string Id, bool Visible)[] columns) =>
        new { columns = columns.Select(column => new { id = column.Id, visible = column.Visible }).ToArray() };

    private static async Task<Body> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Body>(Ct))!;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static StringContent Raw(string json) => new StringContent(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task GetWithNothingSavedIs200WithANullColumnsField()
    {
        using var client = await host.NewClientAsync();

        var response = await client.GetAsync(Route, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // El campo viaja siempre: un 404 sólo significa «backend viejo».
        Assert.Equal("""{"columns":null}""", (await response.Content.ReadAsStringAsync(Ct)).Replace(" ", string.Empty));
    }

    [Fact]
    public async Task PutThenGetKeepsTheOrderAndTheHiddenColumns()
    {
        using var client = await host.NewClientAsync();

        var saved = await client.PutAsJsonAsync(Route, new { columns = Sample }, Ct);
        var read = await ReadAsync(await client.GetAsync(Route, Ct));

        var expected = new List<Column> { new("client", true), new("date", false), new("total", true) };
        Assert.Equal(expected, (await ReadAsync(saved)).Columns);
        Assert.Equal(expected, read.Columns);
    }

    [Fact]
    public async Task PutRespondsWithTheShapeOfTheGet()
    {
        using var client = await host.NewClientAsync();

        var response = await client.PutAsJsonAsync(Route, Columns(("a", true), ("b", false)), Ct);

        Assert.Equal(
            """{"columns":[{"id":"a","visible":true},{"id":"b","visible":false}]}""",
            (await response.Content.ReadAsStringAsync(Ct)).Replace(" ", string.Empty));
    }

    [Fact]
    public async Task PutIsIdempotentAndReplacesTheWholeList()
    {
        using var client = await host.NewClientAsync();
        var first = await client.PutAsJsonAsync(Route, Columns(("a", true), ("b", true)), Ct);
        var again = await client.PutAsJsonAsync(Route, Columns(("a", true), ("b", true)), Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(2, (await ReadAsync(await client.GetAsync(Route, Ct))).Columns!.Count);

        await client.PutAsJsonAsync(Route, Columns(("c", false)), Ct);

        Assert.Equal([new Column("c", false)], (await ReadAsync(await client.GetAsync(Route, Ct))).Columns);
    }

    [Fact]
    public async Task AllColumnsHiddenIsSavedAsIs()
    {
        using var client = await host.NewClientAsync();

        await client.PutAsJsonAsync(Route, Columns(("a", false), ("b", false)), Ct);

        Assert.All((await ReadAsync(await client.GetAsync(Route, Ct))).Columns!, column => Assert.False(column.Visible));
    }

    [Fact]
    public async Task AWellFormedUnknownColumnIdIsSaved()
    {
        // El backend no conoce el catálogo de columnas: lo descarta el cliente.
        using var client = await host.NewClientAsync();

        var response = await client.PutAsJsonAsync(Route, Columns(("future-column_2", true)), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DeleteWithARowRestoresNullAndWithoutOneIsStill204()
    {
        using var client = await host.NewClientAsync();
        await client.PutAsJsonAsync(Route, Columns(("a", true)), Ct);

        var first = await client.DeleteAsync(Route, Ct);
        var second = await client.DeleteAsync(Route, Ct);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Null((await ReadAsync(await client.GetAsync(Route, Ct))).Columns);
    }

    [Fact]
    public async Task TheSameUserHasADifferentListPerTenantAndDeleteOnlyTouchesItsTenant()
    {
        var userId = await host.NewUserAsync();
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();
        using var inA = host.ClientFor(userId, tenantA);
        using var inB = host.ClientFor(userId, tenantB);

        await inA.PutAsJsonAsync(Route, Columns(("a", true)), Ct);
        await inB.PutAsJsonAsync(Route, Columns(("b", false)), Ct);
        Assert.Equal([new Column("a", true)], (await ReadAsync(await inA.GetAsync(Route, Ct))).Columns);
        Assert.Equal([new Column("b", false)], (await ReadAsync(await inB.GetAsync(Route, Ct))).Columns);

        await inA.DeleteAsync(Route, Ct);

        Assert.Null((await ReadAsync(await inA.GetAsync(Route, Ct))).Columns);
        Assert.Equal([new Column("b", false)], (await ReadAsync(await inB.GetAsync(Route, Ct))).Columns);
    }

    [Fact]
    public async Task TwoUsersOfTheSameTenantDoNotSeeEachOthersListNorDeleteIt()
    {
        var tenant = Guid.CreateVersion7();
        using var ana = host.ClientFor(await host.NewUserAsync(), tenant);
        using var beto = host.ClientFor(await host.NewUserAsync(), tenant);

        await ana.PutAsJsonAsync(Route, Columns(("a", true)), Ct);
        Assert.Null((await ReadAsync(await beto.GetAsync(Route, Ct))).Columns);
        await beto.PutAsJsonAsync(Route, Columns(("b", false)), Ct);

        await beto.DeleteAsync(Route, Ct);

        Assert.Equal([new Column("a", true)], (await ReadAsync(await ana.GetAsync(Route, Ct))).Columns);
        Assert.Null((await ReadAsync(await beto.GetAsync(Route, Ct))).Columns);
    }

    [Theory]
    [InlineData("customers")]
    [InlineData("Orders")]
    [InlineData("orders%20")]
    public async Task AnUnknownTableIsA422WithItsCodeInTheThreeMethods(string table)
    {
        using var client = await host.NewClientAsync();
        var route = $"/api/v1/auth/preferences/tables/{table}";

        var get = await client.GetAsync(route, Ct);
        var put = await client.PutAsJsonAsync(route, Columns(("a", true)), Ct);
        var delete = await client.DeleteAsync(route, Ct);

        foreach (var response in new[] { get, put, delete })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal(TableInvalid, await CodeAsync(response));
        }
    }

    [Fact]
    public async Task TheTableIsCheckedBeforeTheColumns()
    {
        using var client = await host.NewClientAsync();

        var response = await client.PutAsync(
            "/api/v1/auth/preferences/tables/customers", Raw("""{"columns":null}"""), Ct);

        Assert.Equal(TableInvalid, await CodeAsync(response));
    }

    public static TheoryData<string> InvalidBodies() =>
    [
        """{"columns":null}""",
        "{}",
        """{"columns":[]}""",
        """{"columns":[null]}""",
        """{"columns":[{"id":"a","visible":true},{"id":"a","visible":false}]}""",
        """{"columns":[{"id":"","visible":true}]}""",
        """{"columns":[{"visible":true}]}""",
        """{"columns":[{"id":null,"visible":true}]}""",
        """{"columns":[{"id":"has space","visible":true}]}""",
        """{"columns":[{"id":"año","visible":true}]}""",
        """{"columns":[{"id":"client\n","visible":true}]}""",
        """{"columns":[{"id":"abcdefghijklmnopqrstuvwxyz0123456","visible":true}]}""",
        """{"columns":[{"id":"a"}]}""",
        """{"columns":[{"id":"a","visible":null}]}""",
        "",
        "null",
    ];

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task InvalidColumnsAreA422WithoutErrorsAndDoNotEraseWhatWasSaved(string body)
    {
        using var client = await host.NewClientAsync();
        await client.PutAsJsonAsync(Route, Columns(("keep", true)), Ct);

        var response = await client.PutAsync(Route, Raw(body), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(raw);
        Assert.Equal(ColumnsInvalid, problem.RootElement.GetProperty("code").GetString());
        Assert.False(problem.RootElement.TryGetProperty("errors", out _));
        Assert.Equal([new Column("keep", true)], (await ReadAsync(await client.GetAsync(Route, Ct))).Columns);
    }

    [Fact]
    public async Task FiftyColumnsAreSavedAndFiftyOneAreRejected()
    {
        using var client = await host.NewClientAsync();
        var fifty = Enumerable.Range(0, 50).Select(index => ($"c{index}", true)).ToArray();
        var fiftyOne = Enumerable.Range(0, 51).Select(index => ($"c{index}", true)).ToArray();

        var accepted = await client.PutAsJsonAsync(Route, Columns(fifty), Ct);
        var rejected = await client.PutAsJsonAsync(Route, Columns(fiftyOne), Ct);

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal(50, (await ReadAsync(await client.GetAsync(Route, Ct))).Columns!.Count);
    }

    [Fact]
    public async Task SeveralFirstPutsAtOnceOnAMissingRowAllRespond200AndLeaveOneWholeList()
    {
        // Dos primeros PUT a la vez chocarían con la clave primaria si el guardado leyera y luego insertara.
        using var client = await host.NewClientAsync();
        var lists = Enumerable.Range(0, 12)
            .Select(index => Enumerable.Range(0, 3).Select(position => ($"l{index}c{position}", position % 2 == 0)).ToArray())
            .ToArray();

        var responses = await Task.WhenAll(lists.Select(list => client.PutAsJsonAsync(Route, Columns(list), Ct)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        for (var index = 0; index < lists.Length; index++)
        {
            // Cada respuesta es lo que guardó su propia petición.
            var expected = lists[index].Select(column => new Column(column.Item1, column.Item2)).ToList();
            Assert.Equal(expected, (await ReadAsync(responses[index])).Columns);
        }

        var final = (await ReadAsync(await client.GetAsync(Route, Ct))).Columns!;
        Assert.Contains(
            lists.Select(list => list.Select(column => new Column(column.Item1, column.Item2)).ToList()),
            candidate => candidate.SequenceEqual(final));
    }

    [Fact]
    public async Task PutAndDeleteAtOnceNeverRespondWithA5xxAndLeaveNothingOrAWholeList()
    {
        using var client = await host.NewClientAsync();
        var list = new[] { ("a", true), ("b", false) };
        var expected = new List<Column> { new("a", true), new("b", false) };

        for (var round = 0; round < 5; round++)
        {
            var requests = new List<Task<HttpResponseMessage>>();
            for (var index = 0; index < 4; index++)
            {
                requests.Add(client.PutAsJsonAsync(Route, Columns(list), Ct));
                requests.Add(client.DeleteAsync(Route, Ct));
            }

            var responses = await Task.WhenAll(requests);

            Assert.All(responses, response => Assert.True((int)response.StatusCode < 500, $"{response.StatusCode}"));
            var final = (await ReadAsync(await client.GetAsync(Route, Ct))).Columns;
            Assert.True(final is null || final.SequenceEqual(expected));
        }
    }

    [Fact]
    public async Task WithoutASessionTheThreeMethodsRespond401()
    {
        using var client = host.Factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route, Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(Route, Columns(("a", true)), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync(Route, Ct)).StatusCode);
    }

    [Fact]
    public async Task WithoutATenantTheStubRejectsBeforeReachingTheEndpoint()
    {
        using var client = host.Factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", Guid.CreateVersion7().ToString());

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route, Ct)).StatusCode);
    }

    [Fact]
    public async Task TheThemePreferenceAndTheTableListDoNotTouchEachOther()
    {
        using var client = await host.NewClientAsync();

        await client.PutAsJsonAsync(ThemeRoute, new { colorScheme = "ocean", mode = "dark" }, Ct);
        Assert.Null((await ReadAsync(await client.GetAsync(Route, Ct))).Columns);

        await client.PutAsJsonAsync(Route, Columns(("a", true)), Ct);
        await client.DeleteAsync(Route, Ct);

        var theme = await client.GetFromJsonAsync<JsonElement>(ThemeRoute, Ct);
        Assert.Equal("ocean", theme.GetProperty("colorScheme").GetString());
        Assert.Equal("dark", theme.GetProperty("mode").GetString());

        await client.PutAsJsonAsync(Route, Columns(("b", false)), Ct);
        await client.PutAsJsonAsync(ThemeRoute, new { colorScheme = "indigo" }, Ct);
        Assert.Equal([new Column("b", false)], (await ReadAsync(await client.GetAsync(Route, Ct))).Columns);
    }

    // --- Sesión real: cookie, X-Tenant-Id y CSRF ---

    [Fact]
    public async Task TheListSurvivesLoggingOutAndInAgain()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new PasswordAuthApiFactory(connectionString);
        using var client = CreateClient(factory);
        var email = NewEmail();
        var owner = await RegisterAndVerifyAsync(client, connectionString, email, Password);
        var put = await SendAsync(client, HttpMethod.Put, owner.TenantId, Columns(("client", true), ("date", false)));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var logout = await PostJsonAsync(client, "/api/v1/auth/logout", new { });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await SendAsync(client, HttpMethod.Get, owner.TenantId)).StatusCode);
        var login = await LoginAsync(client, email, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var read = await ReadAsync(await SendAsync(client, HttpMethod.Get, owner.TenantId));
        Assert.Equal([new Column("client", true), new Column("date", false)], read.Columns);
    }

    [Fact]
    public async Task ASessionWithoutAnActiveTenantGets403AndNeverA500()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new PasswordAuthApiFactory(connectionString);
        using var client = CreateClient(factory);
        var owner = await RegisterAndVerifyAsync(client, connectionString, NewEmail(), Password);
        // Un tenant real de otra persona, con su fila guardada, y uno que no existe: los dos son 403 y ninguno se toca.
        using var strangerClient = CreateClient(factory);
        var stranger = await RegisterAndVerifyAsync(strangerClient, connectionString, NewEmail(), Password);
        await SendAsync(strangerClient, HttpMethod.Put, stranger.TenantId, Columns(("theirs", true)));

        foreach (var tenant in new Guid?[] { null, stranger.TenantId, Guid.CreateVersion7() })
        {
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete })
            {
                var body = method == HttpMethod.Put ? Columns(("a", true)) : null;
                var response = await SendAsync(client, method, tenant, body);

                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Null(await CodeAsync(response));
            }
        }

        // Y con el tenant propio sigue sin haber nada guardado: ninguno de los 403 escribió.
        Assert.Null((await ReadAsync(await SendAsync(client, HttpMethod.Get, owner.TenantId))).Columns);
        Assert.Equal(
            [new Column("theirs", true)],
            (await ReadAsync(await SendAsync(strangerClient, HttpMethod.Get, stranger.TenantId))).Columns);
    }

    [Fact]
    public async Task PutAndDeleteWithoutTheClientHeaderAreRefusedByTheCsrfMiddleware()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new PasswordAuthApiFactory(connectionString);
        using var client = CreateClient(factory);
        var owner = await RegisterAndVerifyAsync(client, connectionString, NewEmail(), Password);
        await SendAsync(client, HttpMethod.Put, owner.TenantId, Columns(("a", true)));

        var put = await SendAsync(client, HttpMethod.Put, owner.TenantId, Columns(("b", true)), csrf: false);
        var delete = await SendAsync(client, HttpMethod.Delete, owner.TenantId, csrf: false);

        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Equal(
            [new Column("a", true)], (await ReadAsync(await SendAsync(client, HttpMethod.Get, owner.TenantId))).Columns);
    }

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, Guid? tenantId, object? body = null, bool csrf = true)
    {
        var request = new HttpRequestMessage(method, Route);
        if (tenantId is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenantId.Value.ToString());
        }

        if (csrf)
        {
            request.Headers.Add("X-Qep-Client", "web");
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return client.SendAsync(request, Ct);
    }

    /// <summary>La base y el host del stub de desarrollo de la clase. Un usuario por prueba: la FK a <c>identity.users</c> lo pide.</summary>
    public sealed class SharedHost : IAsyncLifetime
    {
        private PostgreSqlContainer _database = null!;

        public QepApiFactory Factory { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            _database = await MigratedPostgres.StartAsync(
                async connectionString =>
                {
                    await using var factory = new QepApiFactory(connectionString);
                    _ = factory.Services;
                },
                TestContext.Current.CancellationToken);
            Factory = new QepApiFactory(_database.GetConnectionString());
        }

        public async ValueTask DisposeAsync()
        {
            Factory.Dispose();
            await _database.DisposeAsync();
        }

        public async Task<Guid> NewUserAsync()
        {
            using var scope = Factory.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var identifier = UserId.New();
            dbContext.Users.Add(User.CreateInvited(
                identifier, $"user-{identifier.Value:N}@example.com", DateTimeOffset.UtcNow));
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
            return identifier.Value;
        }

        public HttpClient ClientFor(Guid userId, Guid tenantId)
        {
            var client = Factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Subject-Id", userId.ToString());
            client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
            client.DefaultRequestHeaders.Add("X-Qep-Client", "web");
            return client;
        }

        public async Task<HttpClient> NewClientAsync() => ClientFor(await NewUserAsync(), Guid.CreateVersion7());
    }

    public sealed class QepApiFactory(string connectionString) : WebApplicationFactory<Program>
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
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");
        }
    }
}
