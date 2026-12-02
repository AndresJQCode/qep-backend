using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Shifts;

/// <summary>Spec 2026-12-01 §7.2 contra el esquema real: la tolerancia y la duración máxima en <c>GET /settings</c>, <c>PUT /settings/shifts</c>
/// y las columnas de <c>AddWarehouseShiftSchedules</c>. Host propio por prueba: escriben la fila de ajustes del tenant fijo.</summary>
public sealed class ShiftSettingsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string SettingsUrl => $"{WmsUrl()}/settings";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task GetSettingsCarriesTheShiftDefaultsWithoutARow()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var settings = await JsonOfAsync(await CreateReader(factory).GetAsync(SettingsUrl, Ct));

        Assert.Equal(30, settings.GetProperty("shiftGraceMinutes").GetInt32());
        Assert.Equal(600, settings.GetProperty("maxShiftMinutes").GetInt32());
        Assert.Equal(0, settings.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task PutShiftSettingsCreatesTheRowAuditsAndAnOldPodGetsTheDefaults()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var response = await CreateManager(factory).PutAsJsonAsync($"{SettingsUrl}/shifts", new { shiftGraceMinutes = 45, version = 0 }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var written = await JsonOfAsync(response);
        Assert.Equal((45, 600, 1L), (written.GetProperty("shiftGraceMinutes").GetInt32(), written.GetProperty("maxShiftMinutes").GetInt32(), written.GetProperty("version").GetInt64()));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.settings.updated", TenantId));
        // Un pod viejo que inserta la fila sin las columnas queda con los defaults del owner.
        await ExecuteAsync(database, "DELETE FROM wms.settings");
        await ExecuteAsync(database, "INSERT INTO wms.settings (tenant_id, version, updated_at) VALUES (@t, 1, now())", ("t", Guid.Parse(TenantId)));
        Assert.Equal(30, await ScalarAsync<short>(database, "SELECT shift_grace_minutes FROM wms.settings"));
        Assert.Equal(600, await ScalarAsync<short>(database, "SELECT max_shift_minutes FROM wms.settings"));
    }

    [Fact]
    public async Task PutShiftSettingsWithZeroGraceOnANewRowStoresZero()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var response = await CreateManager(factory).PutAsJsonAsync($"{SettingsUrl}/shifts", new { shiftGraceMinutes = 0, version = 0 }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, (await JsonOfAsync(response)).GetProperty("shiftGraceMinutes").GetInt32());
        Assert.Equal(0, await ScalarAsync<short>(database, "SELECT shift_grace_minutes FROM wms.settings"));
        Assert.Equal(0, (await JsonOfAsync(await CreateReader(factory).GetAsync(SettingsUrl, Ct))).GetProperty("shiftGraceMinutes").GetInt32());
    }

    [Fact]
    public async Task PutShiftSettingsOutOfRangeIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var response = await CreateManager(factory).PutAsJsonAsync(
            $"{SettingsUrl}/shifts", new { shiftGraceMinutes = 121, maxShiftMinutes = 59, version = 0 }, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        var errors = (await JsonOfAsync(response)).GetProperty("errors").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);
        Assert.Equal(["maxShiftMinutes", "shiftGraceMinutes"], errors);
        var check = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database, "INSERT INTO wms.settings (tenant_id, version, updated_at, max_shift_minutes) VALUES (@t, 1, now(), 59)", ("t", Guid.Parse(TenantId))));
        Assert.Equal("CK_settings_max_shift_minutes", check.ConstraintName);
    }

    [Fact]
    public async Task PutShiftSettingsNeedsTaskManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var response = await CreateReader(factory).PutAsJsonAsync($"{SettingsUrl}/shifts", new { shiftGraceMinutes = 45, version = 0 }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.settings"));
    }
}
