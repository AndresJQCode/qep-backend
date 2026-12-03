using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Npgsql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>Spec 2026-11-30 §7.2 (R2) contra el esquema real: <c>GET /settings</c> con modos y umbrales, <c>PUT /settings/assignment</c>
/// y la migración <c>AddAssignmentSettings</c>. Host propio por prueba: escriben la fila de ajustes del tenant fijo y algunas quitan un
/// <c>CHECK</c>.</summary>
public sealed class AssignmentSettingsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string SettingsUrl => $"{WmsUrl()}/settings";

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, object body) =>
        client.PutAsJsonAsync($"{SettingsUrl}/assignment", body, Ct);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    private static (string Type, string Mode)[] ModesOf(JsonElement settings) =>
    [
        .. settings.GetProperty("assignmentModes").EnumerateArray()
            .Select(item => (item.GetProperty("type").GetString()!, item.GetProperty("mode").GetString()!)),
    ];

    [Fact]
    public async Task SettingsCarryEveryTypeAndTheDefaultThresholds()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var settings = await JsonOfAsync(await CreateReader(factory).GetAsync(SettingsUrl, Ct));

        Assert.Equal([("Move", "Free"), ("Count", "Free"), ("Putaway", "Free"), ("Replenish", "Free"), ("Pick", "Free"), ("Pack", "Free"), ("Stage", "Free"), ("Exchange", "Free"), ("CrossDock", "Free")], ModesOf(settings));
        Assert.Equal(10, settings.GetProperty("signalLostMinutes").GetInt32());
        Assert.Equal(30, settings.GetProperty("inactivityMinutes").GetInt32());
        Assert.Equal(0, settings.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task PutAssignmentCreatesTheRowAuditsAndTheReadSeesIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);

        var response = await PutAsync(manager, new
        {
            assignmentModes = new[] { new { type = "Putaway", mode = "Automatic" }, new { type = "Count", mode = "Manual" } },
            signalLostMinutes = 15,
            version = 0,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var written = await JsonOfAsync(response);
        Assert.Equal(1, written.GetProperty("version").GetInt64());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.settings.updated", TenantId));
        var read = await JsonOfAsync(await CreateReader(factory).GetAsync(SettingsUrl, Ct));
        Assert.Equal(
            [("Move", "Free"), ("Count", "Manual"), ("Putaway", "Automatic"), ("Replenish", "Free"), ("Pick", "Free"), ("Pack", "Free"), ("Stage", "Free"), ("Exchange", "Free"), ("CrossDock", "Free")], ModesOf(read));
        Assert.Equal((15, 30), (read.GetProperty("signalLostMinutes").GetInt32(), read.GetProperty("inactivityMinutes").GetInt32()));
        // Las otras secciones siguen igual.
        Assert.False(read.GetProperty("receivingEnabled").GetBoolean());
        Assert.Equal("Off", read.GetProperty("urgentFreeTaskPush").GetString());
    }

    [Fact]
    public async Task MissingTypeKeepsItsMode()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await PutAsync(manager, new { assignmentModes = new[] { new { type = "Count", mode = "Manual" } }, version = 0 });

        var response = await PutAsync(manager, new { assignmentModes = new[] { new { type = "Move", mode = "Manual" } }, version = 1 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var settings = await JsonOfAsync(response);
        Assert.Equal(
            [("Move", "Manual"), ("Count", "Manual"), ("Putaway", "Free"), ("Replenish", "Free"), ("Pick", "Free"), ("Pack", "Free"), ("Stage", "Free"), ("Exchange", "Free"), ("CrossDock", "Free")], ModesOf(settings));
        Assert.Equal(2, settings.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task StaleVersionIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await PutAsync(manager, new { assignmentModes = new[] { new { type = "Count", mode = "Manual" } }, version = 0 });

        var response = await PutAsync(manager, new { assignmentModes = new[] { new { type = "Count", mode = "Automatic" } }, version = 0 });

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("concurrency.conflict", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ChangingAnotherSectionMovesTheSameVersion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await PutAsync(manager, new { assignmentModes = new[] { new { type = "Count", mode = "Manual" } }, version = 0 });
        var push = await manager.PutAsJsonAsync($"{SettingsUrl}/task-push", new { urgentFreeTaskPush = "WarehouseOperators", version = 1 }, Ct);
        Assert.Equal(HttpStatusCode.OK, push.StatusCode);

        var stale = await PutAsync(manager, new { inactivityMinutes = 45, version = 1 });

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        // La respuesta del push trae los modos ya guardados: la sección no los pierde.
        Assert.Equal("Manual", ModesOf(await JsonOfAsync(push)).Single(mode => mode.Type == "Count").Mode);
    }

    [Fact]
    public async Task PutAssignmentSettingsRequiresTaskManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var response = await PutAsync(CreateReader(factory), new { assignmentModes = new[] { new { type = "Count", mode = "Manual" } }, version = 0 });

        // Lo frena la política de la ruta (RequireAuthorization), antes del handler: ese 403 sale sin cuerpo en todo el repo (mismo
        // criterio que WmsSettingsApiTests para /settings/task-push). El 403 con authorization.denied es el del handler (tenant ajeno).
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "wms.settings.updated", TenantId));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.settings"));
    }

    [Fact]
    public async Task ValidationErrorsNameTheItemAndTheThreshold()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var response = await PutAsync(CreateManager(factory), new
        {
            assignmentModes = new[] { new { type = "Teleport", mode = "Free" }, new { type = "Move", mode = "Auto" } },
            signalLostMinutes = 1,
            inactivityMinutes = 241,
            version = 0,
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        var errors = (await JsonOfAsync(response)).GetProperty("errors").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);
        Assert.Equal(["assignmentModes[0].type", "assignmentModes[1].mode", "inactivityMinutes", "signalLostMinutes"], errors);
    }

    [Fact]
    public async Task OtherTenantIs403Never404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var response = await CreateManager(factory).PutAsJsonAsync(
            $"{WmsUrl(OtherTenantId)}/settings/assignment", new { assignmentModes = Array.Empty<object>(), version = 0 }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task TheThresholdChecksAndTheModeCheckBiteInTheDatabase()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await PutAsync(CreateManager(factory), new { version = 0 });

        var signal = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database, "UPDATE wms.settings SET signal_lost_minutes = 61"));
        var mode = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database, "INSERT INTO wms.task_assignment_modes (tenant_id, task_type, mode) VALUES (@t, 'Move', 'Auto')", ("t", Guid.Parse(TenantId))));

        Assert.Equal("CK_settings_signal_lost_minutes", signal.ConstraintName);
        Assert.Equal("CK_task_assignment_modes_mode", mode.ConstraintName);
    }

    [Fact]
    public async Task AnUnknownModeIsSkippedOnRead()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await PutAsync(CreateManager(factory), new { assignmentModes = new[] { new { type = "Count", mode = "Manual" } }, version = 0 });
        // Un pod más nuevo con un modo que este build no conoce: sin el CHECK, como la base de ese pod.
        await ExecuteAsync(database, "ALTER TABLE wms.task_assignment_modes DROP CONSTRAINT \"CK_task_assignment_modes_mode\"");
        await ExecuteAsync(database, "UPDATE wms.task_assignment_modes SET mode = 'RoundRobin' WHERE task_type = 'Count'");

        await using var scope = factory.Services.CreateAsyncScope();
        var modes = await scope.ServiceProvider.GetRequiredService<ITaskAssignmentModeRepository>().FindAsync(Guid.Parse(TenantId), Ct);

        Assert.False(modes.ContainsKey(WarehouseTaskType.Count));
        var settings = await JsonOfAsync(await CreateReader(factory).GetAsync(SettingsUrl, Ct));
        Assert.Equal("Free", ModesOf(settings).Single(item => item.Type == "Count").Mode);
    }

    // Revisión I-1: la fila del modo ya existe pero este pod no la ve (la escribió un pod más nuevo con un modo desconocido, o otra
    // petición entre la lectura y el guardado). El INSERT choca con PK_task_assignment_modes: 412 «recarga», nunca 500.
    [Fact]
    public async Task ARowThisPodCannotSeeIs412AndNot500()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await PutAsync(manager, new { assignmentModes = new[] { new { type = "Count", mode = "Manual" } }, version = 0 });
        await ExecuteAsync(database, "ALTER TABLE wms.task_assignment_modes DROP CONSTRAINT \"CK_task_assignment_modes_mode\"");
        await ExecuteAsync(
            database,
            "INSERT INTO wms.task_assignment_modes (tenant_id, task_type, mode) VALUES (@t, 'Move', 'RoundRobin')",
            ("t", Guid.Parse(TenantId)));

        var response = await PutAsync(manager, new { assignmentModes = new[] { new { type = "Move", mode = "Manual" } }, version = 1 });

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal("concurrency.conflict", await CodeOfAsync(response));
        Assert.Equal(
            "RoundRobin",
            await ScalarAsync<string>(database, "SELECT mode FROM wms.task_assignment_modes WHERE task_type = 'Move'"));
    }

    // Revisión I-1, escenario 2: dos PUT que ponen un tipo sin fila en su valor por defecto no escriben fila ni suben la versión, así que
    // pueden repetirse (o cruzarse) sin chocar.
    [Fact]
    public async Task PuttingATypeAtItsDefaultTwiceWritesNoRow()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await PutAsync(manager, new { assignmentModes = new[] { new { type = "Count", mode = "Manual" } }, version = 0 });

        var first = await PutAsync(manager, new { assignmentModes = new[] { new { type = "Move", mode = "Free" } }, version = 1 });
        var second = await PutAsync(manager, new { assignmentModes = new[] { new { type = "Move", mode = "Free" } }, version = 1 });

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        Assert.Equal(1, (await JsonOfAsync(second)).GetProperty("version").GetInt64());
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.task_assignment_modes WHERE task_type = 'Move'"));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.settings.updated", TenantId));
    }
}
