using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-05 (país de la bodega): el país, la ciudad escrita y la región por HTTP, en el alta, la edición y la lista. El
/// carril <c>CO</c> de siempre lo siguen cubriendo <see cref="WarehouseApiTests"/> y <see cref="WarehouseDepartmentTests"/>.</summary>
public sealed class WarehouseCountryApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string WarehousesUrl => $"{WmsUrl()}/warehouses";

    private static HttpRequestMessage Write(HttpMethod method, string url, object body)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Qep-Client", "web");
        return request;
    }

    private static async Task<JsonElement> CreatedAsync(HttpClient client, object body)
    {
        var response = await client.SendAsync(Write(HttpMethod.Post, WarehousesUrl, body), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return JsonDocument.Parse(await BodyAsync(response)).RootElement.Clone();
    }

    private static async Task<JsonElement> ListedAsync(HttpClient client, string code)
    {
        var response = await client.GetAsync(WarehousesUrl, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("code").GetString() == code).Clone();
    }

    /// <summary>Un 422 <c>validation.failed</c> con el error en <paramref name="field"/> y en ningún otro campo.</summary>
    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field, string what)
    {
        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{what}: {response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        Assert.Equal("validation.failed", document.RootElement.GetProperty("code").GetString());
        var keys = document.RootElement.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToArray();
        Assert.True(keys.SequenceEqual([field]), $"{what}: errors = [{string.Join(", ", keys)}]");
    }

    // Criterio 1: sin país (o en blanco) la bodega es colombiana, como la manda la SPA vieja y Android.
    [Fact]
    public async Task AnAbsentCountryCreatesAColombianWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);

        var absent = await CreatedAsync(client, new { code = "BOG", name = "Bogotá" });
        var empty = await CreatedAsync(client, new { code = "MED", name = "Medellín", country = "" });
        var blank = await CreatedAsync(client, new { code = "CAL", name = "Cali", country = "  " });

        foreach (var warehouse in new[] { absent, empty, blank })
        {
            Assert.Equal("CO", warehouse.GetProperty("country").GetString());
            Assert.Equal(JsonValueKind.Null, warehouse.GetProperty("region").ValueKind);
            Assert.Equal(
                "CO",
                await ScalarAsync<string>(
                    database, "SELECT country FROM wms.warehouses WHERE id = @id", ("id", warehouse.GetProperty("id").GetGuid())));
        }
    }

    // Criterios 3, 4, 5 y 8: cada carril rechaza el campo que no le toca, con su clave en errors, en el alta y en la edición.
    [Theory]
    [InlineData("Country")]
    [InlineData("CO")]
    [InlineData("ES")]
    public async Task EachLaneRejectsTheFieldThatDoesNotBelongWithItsKey(string lane)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var cityId = await AnyCityIdAsync(factory);
        var regionId = await MadridRegionIdAsync(client);
        var existing = await CreatedAsync(client, new { code = "EXIST", name = "Existente" });
        var putUrl = $"{WarehousesUrl}/{existing.GetProperty("id").GetGuid()}";
        var version = existing.GetProperty("version").GetInt64();

        (object Body, string Field)[] cases = lane switch
        {
            "Country" =>
            [
                (new { country = "C" }, "Country"),
                (new { country = "COL" }, "Country"),
                (new { country = "C1" }, "Country"),
                (new { country = "ÑA" }, "Country"),
            ],
            "CO" =>
            [
                (new { country = "CO", cityName = "Bogotá" }, "CityName"),
                (new { country = "CO", regionId }, "RegionId"),
                (new { country = "CO", regionId = Guid.Empty }, "RegionId"),
            ],
            _ =>
            [
                (new { country = "ES", cityId }, "CityId"),
                (new { country = "ES", cityName = "  " + new string('a', 121) + "  " }, "CityName"),
                (new { country = "ES", regionId = Guid.Empty }, "RegionId"),
            ],
        };

        var index = 0;
        foreach (var (body, field) in cases)
        {
            var location = JsonSerializer.SerializeToElement(body);
            var create = new Dictionary<string, object?> { ["code"] = $"N{index++}", ["name"] = "Nueva" };
            var update = new Dictionary<string, object?> { ["name"] = "Existente", ["isActive"] = true, ["version"] = version };
            foreach (var property in location.EnumerateObject())
            {
                create[property.Name] = property.Value;
                update[property.Name] = property.Value;
            }

            await AssertFieldErrorAsync(await client.SendAsync(Write(HttpMethod.Post, WarehousesUrl, create), Ct), field, $"POST {location}");
            await AssertFieldErrorAsync(await client.SendAsync(Write(HttpMethod.Put, putUrl, update), Ct), field, $"PUT {location}");
        }
    }

    // Criterio 5: una región que existe pero es de otro país no ubica la bodega; tampoco una que no existe.
    [Fact]
    public async Task ARegionOfAnotherCountryIsRegionUnknown()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var madrid = await MadridRegionIdAsync(client);

        foreach (var body in new object[]
        {
            new { code = "PAR", name = "París", country = "FR", regionId = madrid },
            new { code = "MAD", name = "Madrid", country = "ES", regionId = Guid.CreateVersion7() },
        })
        {
            var response = await client.SendAsync(Write(HttpMethod.Post, WarehousesUrl, body), Ct);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("wms.warehouse.region_unknown", await CodeOfAsync(response));
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouses WHERE code IN ('PAR', 'MAD')"));
    }

    // Criterio 5: el id de un departamento colombiano (lo que da GET /countries/CO/regions) no es una región de España.
    [Fact]
    public async Task AColombianDepartmentAsRegionIsRegionUnknown()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var department = await ColombianDepartmentRegionIdAsync(client);

        var response = await client.SendAsync(
            Write(HttpMethod.Post, WarehousesUrl, new { code = "MAD", name = "Madrid", country = "ES", regionId = department }), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.warehouse.region_unknown", await CodeOfAsync(response));
    }

    // Criterios 2, 6 y 7: el país en mayúsculas, la ciudad escrita recortada, la región con su nombre; la lista dice lo mismo. La
    // bodega colombiana con ciudad sigue con su departamento y sin región.
    [Fact]
    public async Task ASpanishWarehouseComesBackWithCountryCityNameAndRegion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var madrid = await MadridRegionIdAsync(client);
        var cityId = await AnyCityIdAsync(factory);

        var created = await CreatedAsync(
            client, new { code = "MAD", name = "Madrid", country = "es", cityName = "  Madrid  ", regionId = madrid });
        var colombian = await CreatedAsync(client, new { code = "BOG", name = "Bogotá", cityId });
        var bare = await CreatedAsync(client, new { code = "SEV", name = "Sevilla", country = "ES", cityName = "   " });

        foreach (var warehouse in new[] { created, await ListedAsync(client, "MAD") })
        {
            Assert.Equal("ES", warehouse.GetProperty("country").GetString());
            Assert.Equal(JsonValueKind.Null, warehouse.GetProperty("cityId").ValueKind);
            Assert.Equal("Madrid", warehouse.GetProperty("cityName").GetString());
            Assert.Equal(JsonValueKind.Null, warehouse.GetProperty("departmentId").ValueKind);
            Assert.Equal(JsonValueKind.Null, warehouse.GetProperty("departmentName").ValueKind);
            var region = warehouse.GetProperty("region");
            Assert.Equal(madrid, region.GetProperty("id").GetGuid());
            Assert.Equal("Madrid", region.GetProperty("name").GetString());
        }

        foreach (var warehouse in new[] { colombian, await ListedAsync(client, "BOG") })
        {
            Assert.Equal("CO", warehouse.GetProperty("country").GetString());
            Assert.Equal(cityId, warehouse.GetProperty("cityId").GetGuid());
            Assert.NotEqual(Guid.Empty, warehouse.GetProperty("departmentId").GetGuid());
            Assert.Equal(JsonValueKind.Null, warehouse.GetProperty("region").ValueKind);
        }

        // D-2: sin ciudad ni región la bodega de afuera se crea igual, y la ciudad en blanco se guarda NULL.
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("cityName").ValueKind);
        Assert.Equal(
            "ES|true|true",
            await ScalarAsync<string>(
                database,
                "SELECT country || '|' || (city_name IS NULL) || '|' || (region_id IS NULL) FROM wms.warehouses WHERE id = @id",
                ("id", bare.GetProperty("id").GetGuid())));
    }

    // Criterio 8: pasar una bodega de ES a CO limpia la ciudad escrita y la región (el cuerpo las manda nulas).
    [Fact]
    public async Task UpdatingToColombiaClearsTheForeignFields()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var madrid = await MadridRegionIdAsync(client);
        var cityId = await AnyCityIdAsync(factory);
        var created = await CreatedAsync(client, new { code = "MAD", name = "Madrid", country = "ES", cityName = "Madrid", regionId = madrid });
        var id = created.GetProperty("id").GetGuid();

        var response = await client.SendAsync(
            Write(
                HttpMethod.Put,
                $"{WarehousesUrl}/{id}",
                new { name = "Bogotá", cityId, isActive = true, version = created.GetProperty("version").GetInt64(), country = "CO" }),
            Ct);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        using var document = JsonDocument.Parse(await BodyAsync(response));
        var updated = document.RootElement;
        Assert.Equal("CO", updated.GetProperty("country").GetString());
        Assert.Equal(cityId, updated.GetProperty("cityId").GetGuid());
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("region").ValueKind);
        Assert.Equal(
            "CO|false|true|true",
            await ScalarAsync<string>(
                database,
                "SELECT country || '|' || (city_id IS NULL) || '|' || (city_name IS NULL) || '|' || (region_id IS NULL) FROM wms.warehouses WHERE id = @id",
                ("id", id)));
    }

    // Criterio 9: el alta audita país, ciudad escrita y región; la edición, sólo lo que cambió.
    [Fact]
    public async Task CreateAndUpdateAuditTheLocality()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var madrid = await MadridRegionIdAsync(client);
        var created = await CreatedAsync(client, new { code = "MAD", name = "Madrid", country = "ES", cityName = "Madrid", regionId = madrid });
        var id = created.GetProperty("id").GetGuid();

        Assert.Equal(
            $"ES|Madrid|{madrid}",
            await ScalarAsync<string>(
                database,
                """
                SELECT (changed_fields ->> 'country') || '|' || (changed_fields ->> 'cityName') || '|' || (changed_fields ->> 'regionId')
                FROM audit.entries WHERE action = 'wms.warehouse.created' AND resource_id = @id
                """,
                ("id", id.ToString())));

        var response = await client.SendAsync(
            Write(
                HttpMethod.Put,
                $"{WarehousesUrl}/{id}",
                new
                {
                    name = "Madrid",
                    isActive = true,
                    version = created.GetProperty("version").GetInt64(),
                    country = "ES",
                    cityName = "Alcalá de Henares",
                    regionId = madrid,
                }),
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));

        Assert.Equal(
            "Alcalá de Henares|false|false",
            await ScalarAsync<string>(
                database,
                """
                SELECT (changed_fields ->> 'cityName') || '|' || ((changed_fields ->> 'country') IS NOT NULL) || '|' || ((changed_fields ->> 'regionId') IS NOT NULL)
                FROM audit.entries WHERE action = 'wms.warehouse.updated' AND resource_id = @id
                """,
                ("id", id.ToString())));
    }
}
