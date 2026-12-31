using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Pos.Application.Restaurant;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Pos.IntegrationTests.PosApiHarness;

namespace Modules.Pos.IntegrationTests;

/// <summary>Un tenant con `pos` y `restaurant` prendidas y un cliente que puede todo en el salón.</summary>
internal sealed record RestaurantTenant(PosTenant Tenant, HttpClient Manager)
{
    public static readonly string[] ManagerPermissions =
    [
        RestaurantPermissions.TableRead,
        RestaurantPermissions.TableServe,
        RestaurantPermissions.LayoutManage,
        RestaurantPermissions.ItemCancel,
        RestaurantPermissions.KitchenOperate,
    ];

    public static readonly string[] WaiterPermissions =
    [
        RestaurantPermissions.TableRead,
        RestaurantPermissions.TableServe,
    ];

    public string Url => $"/api/v1/tenants/{Tenant.TenantId}/restaurant";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <param name="factory">La API de la prueba.</param>
    public static async Task<RestaurantTenant> ArrangeAsync(QepApiFactory factory, PostgreSqlContainer database)
    {
        var tenant = await RegisterTenantAsync(factory);
        await EnablePosAsync(database, tenant.TenantId);
        await EnableRestaurantAsync(database, tenant.TenantId);
        return new RestaurantTenant(
            tenant, CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagerPermissions));
    }

    public static DiningTableRequest Table(Guid id, string name, decimal x, decimal z = 3m, decimal rotation = 0m) =>
        new(id, name, 4, "Square", x, z, 0.95m, 0.95m, rotation);

    public static FloorLayoutRequest Layout(params DiningTableRequest[] tables) => new(18m, 12m, [], tables, []);

    public Task<HttpResponseMessage> PutAsync(HttpClient client, long? version, FloorLayoutRequest layout)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"{Url}/layout") { Content = JsonContent.Create(layout) };
        if (version is { } value)
        {
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{value}\"");
        }

        return client.SendAsync(request, Ct);
    }

    public async Task<FloorDto> SaveAsync(long version, FloorLayoutRequest layout)
    {
        var response = await PutAsync(Manager, version, layout);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {text}");
        var floor = await response.Content.ReadFromJsonAsync<FloorDto>(Ct);
        Assert.NotNull(floor);
        return floor;
    }

    public async Task<FloorDto> GetAsync()
    {
        var floor = await Manager.GetFromJsonAsync<FloorDto>($"{Url}/floor", Ct);
        Assert.NotNull(floor);
        return floor;
    }

    /// <summary>Abre una transacción que toma un candado y lo retiene hasta que se deshaga.</summary>
    public static async Task<NpgsqlTransaction> HoldAsync(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Ct);
        return transaction;
    }

    /// <summary>Cuántas peticiones están haciendo fila por un candado de las cuentas.</summary>
    public static Task<long> WaitingOnTableChecksAsync(PostgreSqlContainer database) =>
        WaitingOnAsync(database, "table_checks");

    /// <summary>Cuántas peticiones están haciendo fila por un candado con una consulta sobre esa tabla.</summary>
    public static Task<long> WaitingOnAsync(PostgreSqlContainer database, string table) =>
        CountAsync(
            database,
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%' || @table || '%'
            """,
            ("table", table));

    /// <summary>El cuerpo de un problema, ya comprobado su estado y su código.</summary>
    public static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {text}");
        var problem = JsonDocument.Parse(text).RootElement.Clone();
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }
}
