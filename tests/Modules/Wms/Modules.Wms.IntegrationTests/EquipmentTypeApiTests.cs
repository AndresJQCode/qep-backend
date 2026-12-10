using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Infrastructure.Persistence;
using static Modules.Wms.IntegrationTests.EquipmentTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (equipos de picking) §6.2: el catálogo de tipos de equipo del tenant por HTTP.</summary>
public sealed class EquipmentTypeApiTests
{
    private static readonly string[] SeedNames =
        ["Canastilla", "Carro de picking", "Contenedor", "Estibador manual", "Montacargas", "Transpaleta eléctrica"];

    [Fact]
    public async Task ATenantWithWmsListsTheSixSeedsWithoutCreatingAnything()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateReader(factory);

        var items = (await ListTypesAsync(client)).GetProperty("items").EnumerateArray().ToList();

        // Por nombre sin mayúsculas, que es como las lista el backend.
        Assert.Equal(SeedNames, items.Select(item => item.GetProperty("name").GetString()!).ToArray());
        Assert.All(items, item =>
        {
            Assert.True(item.GetProperty("isSeed").GetBoolean());
            Assert.False(item.GetProperty("inUse").GetBoolean());
            Assert.Equal(1, item.GetProperty("version").GetInt64());
        });
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.equipment_type_seeds"));
    }

    [Fact]
    public async Task ConcurrentFirstReadsSeedOnlyOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateReader(factory);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.GetAsync(TypesUrl(), Ct)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(6L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.equipment_types"));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.equipment_type_seeds"));
    }

    [Fact]
    public async Task ARenamedSeedStaysASeedAndADeletedSeedDoesNotComeBack()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var cart = await TypeIdAsync(client, "Carro de picking");
        var crate = await TypeIdAsync(client, "Canastilla");

        var renamed = await JsonAsync(
            await client.SendAsync(Write(HttpMethod.Put, $"{TypesUrl()}/{cart}", new { name = "Carro de recolección", version = 1 }), Ct),
            HttpStatusCode.OK);
        Assert.True(renamed.GetProperty("isSeed").GetBoolean());
        Assert.Equal(2, renamed.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Write(HttpMethod.Delete, $"{TypesUrl()}/{crate}"), Ct)).StatusCode);

        var names = (await ListTypesAsync(client)).GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("name").GetString()!).ToArray();

        // Ni el nombre viejo del renombrado ni el borrado reaparecen: la marca por tenant impide sembrar otra vez.
        Assert.Equal(5, names.Length);
        Assert.Contains("Carro de recolección", names);
        Assert.DoesNotContain("Carro de picking", names);
        Assert.DoesNotContain("Canastilla", names);
    }

    [Fact]
    public async Task ATakenNameIs409NameTakenRegardlessOfCase()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);

        var created = await CreateTypeAsync(client, "Zorra hidráulica");
        Assert.False(created.GetProperty("isSeed").GetBoolean());
        Assert.Equal(1, created.GetProperty("version").GetInt64());

        foreach (var name in new[] { "ZORRA HIDRÁULICA", "zorra hidráulica", "Montacargas" })
        {
            var response = await client.SendAsync(Write(HttpMethod.Post, TypesUrl(), new { name }), Ct);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("wms.equipment_type.name_taken", await CodeOfAsync(response));
        }

        // Renombrar a otro que ya existe también choca; renombrar a sí mismo con otra capitalización es válido (S-4).
        var id = created.GetProperty("id").GetGuid();
        var clash = await client.SendAsync(Write(HttpMethod.Put, $"{TypesUrl()}/{id}", new { name = "CONTENEDOR", version = 1 }), Ct);
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Equal("wms.equipment_type.name_taken", await CodeOfAsync(clash));
        var own = await client.SendAsync(Write(HttpMethod.Put, $"{TypesUrl()}/{id}", new { name = "ZORRA HIDRÁULICA", version = 1 }), Ct);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    [Fact]
    public async Task TwoCreatesWithTheSameNameAtOnceGiveOne201AndOne409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        // Con las semillas ya puestas, para que la carrera sea sólo por el nombre.
        await ListTypesAsync(client);

        var responses = await Task.WhenAll(
            client.SendAsync(Write(HttpMethod.Post, TypesUrl(), new { name = "Carretilla" }), Ct),
            client.SendAsync(Write(HttpMethod.Post, TypesUrl(), new { name = "carretilla" }), Ct));

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Conflict],
            responses.Select(response => response.StatusCode).Order().ToArray());
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.equipment_types WHERE lower(name) = 'carretilla'"));
    }

    [Fact]
    public async Task RenamingWithAStaleVersionIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var id = await TypeIdAsync(client, "Contenedor");
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.SendAsync(Write(HttpMethod.Put, $"{TypesUrl()}/{id}", new { name = "Contenedor grande", version = 1 }), Ct)).StatusCode);

        var stale = await client.SendAsync(Write(HttpMethod.Put, $"{TypesUrl()}/{id}", new { name = "Contenedor chico", version = 1 }), Ct);

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", await CodeOfAsync(stale));
    }

    [Fact]
    public async Task DeletingATypeWithEquipmentIs422InUseAndTheListSaysInUse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var cart = await TypeIdAsync(client, "Carro de picking");
        // Un equipo Retired también cuenta: es lo que frena la FK (S-6).
        await CreateEquipmentAsync(client, warehouse.Id, "CAR-1", cart, status: "Retired");

        var response = await client.SendAsync(Write(HttpMethod.Delete, $"{TypesUrl()}/{cart}"), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.equipment_type.in_use", await CodeOfAsync(response));
        var items = (await ListTypesAsync(client)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(1, items.Count(item => item.GetProperty("inUse").GetBoolean()));
        Assert.True(items.Single(item => item.GetProperty("id").GetGuid() == cart).GetProperty("inUse").GetBoolean());
    }

    [Fact]
    public async Task TheForeignKeyAloneAnswersInUseWhenTheCheckIsSkipped()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var cart = await TypeIdAsync(client, "Carro de picking");

        // Se salta la consulta previa del handler: el tipo se borra por el repositorio y el equipo entra por SQL antes de guardar, así
        // que el 23001 sale de FK_equipment_type y lo traduce WmsUnitOfWork.
        await using var scope = factory.Services.CreateAsyncScope();
        var types = scope.ServiceProvider.GetRequiredService<IEquipmentTypeRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var type = await types.FindAsync(Guid.Parse(TenantId), cart, Ct);
        Assert.NotNull(type);
        types.Remove(type);
        await scope.ServiceProvider.GetRequiredService<WmsDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO wms.equipment (id, tenant_id, warehouse_id, type_id, code, name, quantity, status, version, created_at, updated_at)
            VALUES ({Guid.CreateVersion7()}, {Guid.Parse(TenantId)}, {warehouse.Id}, {cart}, 'RAW-1', 'Directo', 1, 'Active', 1, now(), now())
            """,
            Ct);

        var failure = await Assert.ThrowsAsync<WmsDomainException>(() => unitOfWork.SaveChangesAsync(Ct));

        Assert.Equal("wms.equipment_type.in_use", failure.Code);
    }

    [Fact]
    public async Task DeletingAnUnusedTypeIs204()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var created = await CreateTypeAsync(client, "Zorra");
        var id = created.GetProperty("id").GetGuid();

        var response = await client.SendAsync(Write(HttpMethod.Delete, $"{TypesUrl()}/{id}"), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain(
            (await ListTypesAsync(client)).GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task EveryTypeWriteLeavesAnAuditEntry()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);

        var created = await CreateTypeAsync(client, "Zorra");
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.equipment_type.created", id.ToString()));

        var update = await client.SendAsync(Write(HttpMethod.Put, $"{TypesUrl()}/{id}", new { name = "Zorra manual", version = 1 }), Ct);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.equipment_type.updated", id.ToString()));

        var delete = await client.SendAsync(Write(HttpMethod.Delete, $"{TypesUrl()}/{id}"), Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.equipment_type.deleted", id.ToString()));
        // La siembra la hace el sistema y no deja auditoría (S-3).
        Assert.Equal(
            0L,
            await ScalarAsync<long>(database, "SELECT count(*) FROM audit.entries WHERE action LIKE 'wms.equipment_type.%' AND resource_id <> @id", ("id", id.ToString())));
    }

    [Fact]
    public async Task AnEmptyNameIs422WithTheNameField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);

        var response = await client.SendAsync(Write(HttpMethod.Post, TypesUrl(), new { name = "   " }), Ct);

        var body = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("validation.failed", body.GetProperty("code").GetString());
        Assert.True(body.GetProperty("errors").TryGetProperty("Name", out var nameErrors));
        Assert.NotEmpty(nameErrors.EnumerateArray());
        var tooLong = await client.SendAsync(Write(HttpMethod.Post, TypesUrl(), new { name = new string('x', 81) }), Ct);
        var tooLongBody = await JsonAsync(tooLong, HttpStatusCode.UnprocessableEntity);
        Assert.True(tooLongBody.GetProperty("errors").TryGetProperty("Name", out var longErrors));
        Assert.NotEmpty(longErrors.EnumerateArray());
    }

    [Fact]
    public async Task AReaderListsButCannotWriteAndAnotherTenantsRouteIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);
        using var manager = CreateManager(factory);
        var id = await TypeIdAsync(manager, "Contenedor");

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(TypesUrl(), Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden, (await reader.SendAsync(Write(HttpMethod.Post, TypesUrl(), new { name = "X" }), Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await reader.SendAsync(Write(HttpMethod.Put, $"{TypesUrl()}/{id}", new { name = "X", version = 1 }), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.SendAsync(Write(HttpMethod.Delete, $"{TypesUrl()}/{id}"), Ct)).StatusCode);

        // La ruta de otro tenant: 403 y no 404, también para quien administra el suyo.
        var other = TypesUrl(OtherTenantId);
        var read = await manager.GetAsync(other, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(read));
        Assert.Equal(
            HttpStatusCode.Forbidden, (await manager.SendAsync(Write(HttpMethod.Post, other, new { name = "X" }), Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden, (await manager.SendAsync(Write(HttpMethod.Delete, $"{other}/{id}"), Ct)).StatusCode);
    }

    [Fact]
    public async Task AnUnknownTypeIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var unknown = Guid.CreateVersion7();

        var update = await client.SendAsync(Write(HttpMethod.Put, $"{TypesUrl()}/{unknown}", new { name = "X", version = 1 }), Ct);
        var delete = await client.SendAsync(Write(HttpMethod.Delete, $"{TypesUrl()}/{unknown}"), Ct);

        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal("wms.equipment_type.not_found", await CodeOfAsync(update));
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal("wms.equipment_type.not_found", await CodeOfAsync(delete));
    }
}
