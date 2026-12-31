using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Hr.Application;
using Npgsql;
using static Modules.Hr.IntegrationTests.HrApiHarness;
using static Modules.Hr.IntegrationTests.HrApiSeeds;

namespace Modules.Hr.IntegrationTests;

/// <summary>
/// Tarjeta 963: a qué cargo reporta cada cargo. Cada prueba arma sus cargos en su propio tenant.
/// </summary>
public sealed class PositionReportsToApiTests : IClassFixture<HrApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HrApiFixture _fixture;

    public PositionReportsToApiTests(HrApiFixture fixture) => _fixture = fixture;

    private static Task<JsonElement> CreateAsync(HrTenant tenant, object body) =>
        CreatedAsync(tenant.Hr, $"{tenant.Url}/positions", body);

    private static Guid IdOf(JsonElement position) => position.GetProperty("id").GetGuid();

    private static string UrlOf(HrTenant tenant, JsonElement position) => $"{tenant.Url}/positions/{IdOf(position)}";

    private static Task<HttpResponseMessage> UpdateAsync(HrTenant tenant, JsonElement position, long version, object body) =>
        PutAsync(tenant.Hr, UrlOf(tenant, position), body, $"\"{version}\"");

    private static async Task<JsonElement> UpdatedAsync(HrTenant tenant, JsonElement position, long version, object body)
    {
        var response = await UpdateAsync(tenant, position, version, body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    private static async Task<JsonElement> StoredAsync(HrTenant tenant, JsonElement position)
    {
        var settings = await JsonOfAsync(await tenant.Hr.GetAsync($"{tenant.Url}/settings", Ct));
        return settings.GetProperty("positions").EnumerateArray().Single(stored => IdOf(stored) == IdOf(position));
    }

    private static Guid? BossOf(JsonElement position) =>
        position.GetProperty("reportsToId").ValueKind == JsonValueKind.Null ? null : position.GetProperty("reportsToId").GetGuid();

    private static int? FrequencyOf(JsonElement position) =>
        position.GetProperty("examFrequencyMonths").ValueKind == JsonValueKind.Null
            ? null
            : position.GetProperty("examFrequencyMonths").GetInt32();

    private static long VersionOf(JsonElement position) => position.GetProperty("version").GetInt64();

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        var problem = await JsonOfAsync(response);
        Assert.Equal(code, CodeOf(problem));
        return problem;
    }

    private static string[] ErrorKeysOf(JsonElement problem) =>
        problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToArray();

    [Fact]
    public async Task CreatingWithABossAndAFrequencyAnswersBoth()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });

        var position = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(boss), examFrequencyMonths = 12 });

        Assert.Equal(IdOf(boss), BossOf(position));
        Assert.Equal(12, FrequencyOf(position));
        Assert.Equal(1, VersionOf(position));
        var stored = await StoredAsync(tenant, position);
        Assert.Equal(IdOf(boss), BossOf(stored));
        Assert.Equal(12, FrequencyOf(stored));
    }

    [Fact]
    public async Task CreatingWithOnlyANameHasNoBoss()
    {
        using var tenant = await NewTenantAsync(_fixture);

        var position = await CreateAsync(tenant, new { name = "Analista" });

        Assert.Null(BossOf(position));
        Assert.Null(FrequencyOf(position));
    }

    [Fact]
    public async Task UpdatingOnlyTheNameKeepsBossAndFrequency()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(boss), examFrequencyMonths = 12 });

        var updated = await UpdatedAsync(tenant, position, 1, new { name = "Analista sénior" });

        Assert.Equal("Analista sénior", updated.GetProperty("name").GetString());
        Assert.Equal(IdOf(boss), BossOf(updated));
        Assert.Equal(12, FrequencyOf(updated));
        Assert.Equal(2, VersionOf(updated));
    }

    [Fact]
    public async Task ANullBossClearsItAndKeepsTheFrequency()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(boss), examFrequencyMonths = 12 });

        var updated = await UpdatedAsync(tenant, position, 1, new { name = "Analista", reportsToId = (Guid?)null });

        Assert.Null(BossOf(updated));
        Assert.Equal(12, FrequencyOf(updated));
        Assert.Null(BossOf(await StoredAsync(tenant, position)));
    }

    [Fact]
    public async Task ANullFrequencyClearsItAndKeepsTheBoss()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(boss), examFrequencyMonths = 12 });

        var updated = await UpdatedAsync(tenant, position, 1, new { name = "Analista", examFrequencyMonths = (int?)null });

        Assert.Null(FrequencyOf(updated));
        Assert.Equal(IdOf(boss), BossOf(updated));
    }

    [Fact]
    public async Task UpdatingEverythingBumpsTheVersionOnce()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista" });

        var updated = await UpdatedAsync(
            tenant, position, 1, new { name = "Analista sénior", reportsToId = IdOf(boss), examFrequencyMonths = 6 });

        Assert.Equal(2, VersionOf(updated));
        Assert.Equal("Analista sénior", updated.GetProperty("name").GetString());
        Assert.Equal(IdOf(boss), BossOf(updated));
        Assert.Equal(6, FrequencyOf(updated));
    }

    [Fact]
    public async Task ReportingToItselfOrToADescendantIsACycle()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var top = await CreateAsync(tenant, new { name = "Gerente" });
        var middle = await CreateAsync(tenant, new { name = "Coordinador", reportsToId = IdOf(top) });
        var bottom = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(middle) });

        foreach (var reportsToId in new[] { IdOf(top), IdOf(bottom) })
        {
            var problem = await ProblemAsync(
                await UpdateAsync(tenant, top, 1, new { name = "Gerente", reportsToId }),
                HttpStatusCode.UnprocessableEntity,
                "hr.position.reports_to_cycle");

            Assert.Equal(["reportsToId"], ErrorKeysOf(problem));
        }

        var stored = await StoredAsync(tenant, top);
        Assert.Null(BossOf(stored));
        Assert.Equal(1, VersionOf(stored));
    }

    [Fact]
    public async Task ABossOfAnotherTenantAnswersLikeAnUnknownOne()
    {
        using var tenant = await NewTenantAsync(_fixture);
        using var other = await NewTenantAsync(_fixture);
        var foreign = await CreateAsync(other, new { name = "Gerente" });
        var unknownId = Guid.CreateVersion7();

        var ofAnotherTenant = await ProblemAsync(
            await tenant.Hr.PostAsync($"{tenant.Url}/positions", Body(new { name = "Analista", reportsToId = IdOf(foreign) }), Ct),
            HttpStatusCode.UnprocessableEntity,
            "hr.position.reports_to_invalid");
        var unknown = await ProblemAsync(
            await tenant.Hr.PostAsync($"{tenant.Url}/positions", Body(new { name = "Analista", reportsToId = unknownId }), Ct),
            HttpStatusCode.UnprocessableEntity,
            "hr.position.reports_to_invalid");

        Assert.Equal(unknown.GetProperty("detail").GetString(), ofAnotherTenant.GetProperty("detail").GetString());
        Assert.Equal(unknown.GetProperty("errors").GetRawText(), ofAnotherTenant.GetProperty("errors").GetRawText());
        Assert.DoesNotContain(IdOf(foreign).ToString(), ofAnotherTenant.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(unknownId.ToString(), unknown.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    private static System.Net.Http.Json.JsonContent Body<T>(T value) => System.Net.Http.Json.JsonContent.Create(value);

    [Fact]
    public async Task AnArchivedBossIsRejectedUnlessItIsTheCurrentOne()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(boss) });
        var other = await CreateAsync(tenant, new { name = "Auxiliar" });
        var archive = await tenant.Hr.PostAsync($"{UrlOf(tenant, boss)}/archive", null, Ct);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);

        await ProblemAsync(
            await UpdateAsync(tenant, other, 1, new { name = "Auxiliar", reportsToId = IdOf(boss) }),
            HttpStatusCode.UnprocessableEntity,
            "hr.position.reports_to_invalid");
        var kept = await UpdatedAsync(tenant, position, 1, new { name = "Analista", reportsToId = IdOf(boss) });

        Assert.Equal(IdOf(boss), BossOf(kept));
    }

    [Fact]
    public async Task ARejectedBossSavesNothing()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var position = await CreateAsync(tenant, new { name = "Analista" });

        await ProblemAsync(
            await UpdateAsync(tenant, position, 1, new { name = "Otro nombre", reportsToId = Guid.CreateVersion7() }),
            HttpStatusCode.UnprocessableEntity,
            "hr.position.reports_to_invalid");

        var stored = await StoredAsync(tenant, position);
        Assert.Equal("Analista", stored.GetProperty("name").GetString());
        Assert.Equal(1, VersionOf(stored));
    }

    [Fact]
    public async Task ThePutStillNeedsIfMatch()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista" });
        var body = new { name = "Analista", reportsToId = IdOf(boss) };

        var without = await PutAsync(tenant.Hr, UrlOf(tenant, position), body, ifMatch: null);
        var stale = await UpdateAsync(tenant, position, 7, body);

        Assert.Equal(HttpStatusCode.PreconditionRequired, without.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
    }

    [Fact]
    public async Task AnotherTenantWriteIs403()
    {
        using var tenant = await NewTenantAsync(_fixture);
        using var other = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista" });

        var response = await PutAsync(
            other.Hr, UrlOf(tenant, position), new { name = "Otra", reportsToId = IdOf(boss) }, ifMatch: null);

        await ProblemAsync(response, HttpStatusCode.Forbidden, "authorization.denied");
    }

    [Fact]
    public async Task ATakenNameIsStill409()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista" });

        var response = await UpdateAsync(tenant, position, 1, new { name = "Coordinador", reportsToId = IdOf(boss) });

        await ProblemAsync(response, HttpStatusCode.Conflict, "hr.settings.name_taken");
    }

    [Fact]
    public async Task ChangingTheBossIsAudited()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista" });

        await UpdatedAsync(tenant, position, 1, new { name = "Analista", reportsToId = IdOf(boss) });

        var first = Assert.Single(await UpdatedFieldsAsync(IdOf(position)));
        Assert.Equal(["reportsToId"], first);

        await UpdatedAsync(tenant, position, 2, new { name = "Analista sénior", reportsToId = IdOf(boss) });

        var all = await UpdatedFieldsAsync(IdOf(position));
        Assert.Equal(["name", "reportsToId"], all.Select(fields => string.Join(',', fields)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task DeletingAPositionThatAnotherReportsToIs409()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(boss) });

        await ProblemAsync(await tenant.Hr.DeleteAsync(UrlOf(tenant, boss), Ct), HttpStatusCode.Conflict, "hr.settings.in_use");
        Assert.Equal("Coordinador", (await StoredAsync(tenant, boss)).GetProperty("name").GetString());

        // También si quien le reporta está archivado.
        Assert.Equal(HttpStatusCode.OK, (await tenant.Hr.PostAsync($"{UrlOf(tenant, position)}/archive", null, Ct)).StatusCode);
        await ProblemAsync(await tenant.Hr.DeleteAsync(UrlOf(tenant, boss), Ct), HttpStatusCode.Conflict, "hr.settings.in_use");

        await UpdatedAsync(tenant, position, 2, new { name = "Analista", reportsToId = (Guid?)null });
        Assert.Equal(HttpStatusCode.NoContent, (await tenant.Hr.DeleteAsync(UrlOf(tenant, boss), Ct)).StatusCode);
    }

    [Fact]
    public async Task APositionThatAnotherReportsToIsInUse()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(boss) });

        Assert.True((await StoredAsync(tenant, boss)).GetProperty("inUse").GetBoolean());
        Assert.False((await StoredAsync(tenant, position)).GetProperty("inUse").GetBoolean());
        var updated = await UpdatedAsync(tenant, boss, 1, new { name = "Coordinador general" });
        Assert.True(updated.GetProperty("inUse").GetBoolean());
    }

    [Fact]
    public async Task ArchivingAPositionThatAnotherReportsToIsAllowed()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var boss = await CreateAsync(tenant, new { name = "Coordinador" });
        var position = await CreateAsync(tenant, new { name = "Analista", reportsToId = IdOf(boss) });

        var response = await tenant.Hr.PostAsync($"{UrlOf(tenant, boss)}/archive", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(IdOf(boss), BossOf(await StoredAsync(tenant, position)));
    }

    // La «otra petición»: toma el candado del árbol del tenant y pone A bajo B sin confirmar todavía. El PUT de B bajo A tiene que
    // esperar y, al leer la lista después del candado, ver lo que la otra confirmó.
    [Fact]
    public async Task TwoSimultaneousChangesCannotCloseACycle()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var a = await CreateAsync(tenant, new { name = "Gerente" });
        var b = await CreateAsync(tenant, new { name = "Coordinador" });
        await using var holder = await HoldTreeLockAsync(tenant);
        await using (var update = new NpgsqlCommand(
            "UPDATE hr.positions SET reports_to_id = @boss, version = version + 1 WHERE id = @id", holder.Connection, holder.Transaction))
        {
            update.Parameters.AddWithValue("boss", IdOf(b));
            update.Parameters.AddWithValue("id", IdOf(a));
            await update.ExecuteNonQueryAsync(Ct);
        }

        var saving = UpdateAsync(tenant, b, 1, new { name = "Coordinador", reportsToId = IdOf(a) });
        await WaitUntilItWaitsForTheTreeAsync(saving);
        await holder.Transaction.CommitAsync(Ct);

        await ProblemAsync(await saving, HttpStatusCode.UnprocessableEntity, "hr.position.reports_to_cycle");
        Assert.Equal(IdOf(b), BossOf(await StoredAsync(tenant, a)));
        Assert.Null(BossOf(await StoredAsync(tenant, b)));
    }

    [Fact]
    public async Task SavingWithoutABossDoesNotWaitForTheTree()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var position = await CreateAsync(tenant, new { name = "Analista" });
        await using var holder = await HoldTreeLockAsync(tenant);

        var response = await UpdateAsync(tenant, position, 1, new { name = "Analista sénior" }).WaitAsync(LockWaitTimeout, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static readonly TimeSpan LockWaitTimeout = TimeSpan.FromSeconds(15);

    private string ConnectionString =>
        _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;

    private sealed record TreeLock(NpgsqlConnection Connection, NpgsqlTransaction Transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    private async Task<TreeLock> HoldTreeLockAsync(HrTenant tenant)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(@namespace, hashtext(@tenant))", connection, transaction);
        command.Parameters.AddWithValue("namespace", PositionTreeLock.Namespace);
        command.Parameters.AddWithValue("tenant", tenant.Id.ToString("D"));
        await command.ExecuteNonQueryAsync(Ct);
        return new TreeLock(connection, transaction);
    }

    // Sondeo con tope: la escritura tiene que estar esperando el candado, no sólo demorada. Si termina sin esperar, la prueba falla
    // diciendo eso.
    private async Task WaitUntilItWaitsForTheTreeAsync(Task saving)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < LockWaitTimeout)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT count(*) FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted AND classid = @namespace::oid
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """,
                connection);
            command.Parameters.AddWithValue("namespace", PositionTreeLock.Namespace);
            if ((long)(await command.ExecuteScalarAsync(Ct))! > 0)
            {
                return;
            }

            Assert.False(saving.IsCompleted, "The write finished without waiting for the position tree lock.");
            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }

        Assert.Fail("The write never waited for the position tree lock.");
    }

    // La auditoría no tiene API de lectura acá. Cada fila es la lista de campos de un «hr.settings.updated» del cargo.
    private async Task<List<string[]>> UpdatedFieldsAsync(Guid positionId)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT row_to_json(a)::text FROM audit.entries a WHERE action = 'hr.settings.updated' AND resource_id = @id",
            connection);
        command.Parameters.AddWithValue("id", positionId.ToString());
        var rows = new List<string[]>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            using var row = JsonDocument.Parse(reader.GetString(0));
            rows.Add(row.RootElement.GetProperty("changed_fields").EnumerateArray().Select(field => field.GetString()!).ToArray());
        }

        return rows;
    }
}
