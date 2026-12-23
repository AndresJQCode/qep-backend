using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-15, tarea 1.4: los roles por HTTP, de punta a punta, con la base migrada. Datos de seed: «Desarrollador», «Diseñador».</summary>
public sealed class ProjectRolesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string RolesUrl(string tenantId = TenantId) => $"{ProjectsUrl(tenantId)}/roles";

    private static object Row(Guid id, string name, decimal rate, bool archived = false) =>
        new { id, name, hourlyRate = rate, archived };

    private static async Task<List<ProjectRoleDto>> RolesOfAsync(HttpResponseMessage response)
    {
        var roles = await response.Content.ReadFromJsonAsync<List<ProjectRoleDto>>(Ct);
        Assert.NotNull(roles);
        return roles;
    }

    // El DTO lleva una lista (rates): el Equals de un record la compara por referencia, así que se compara su forma en texto. Las cifras van sin ceros
    // de más: la respuesta del PUT trae 120000 y la lectura de la base 120000.00, que es el mismo valor.
    private static string Shape(IEnumerable<ProjectRoleDto> roles) =>
        string.Join(
            ";",
            roles.Select(role =>
                $"{role.Id}|{role.Name}|{role.HourlyRate:0.####}|{role.Archived}|{role.QuotationCount}|"
                + string.Join(",", (role.Rates ?? []).Select(rate => $"{rate.Currency}:{rate.HourlyRate:0.####}"))));

    private static object RatesRow(Guid id, string name, params (string Currency, decimal HourlyRate)[] rates) =>
        new { id, name, archived = false, rates = rates.Select(rate => new { currency = rate.Currency, hourlyRate = rate.HourlyRate }).ToArray() };

    private static (string Currency, decimal HourlyRate)[] RatesOf(ProjectRoleDto role) =>
        [.. role.Rates!.Select(rate => (rate.Currency, rate.HourlyRate))];

    private static async Task<List<ProjectRoleDto>> GetRolesAsync(HttpClient client)
    {
        using var response = await client.GetAsync(RolesUrl(), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await RolesOfAsync(response);
    }

    [Fact]
    public async Task PutRolesCreatesRenamesArchivesRestoresAndKeepsTheOrder()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var developer = Guid.CreateVersion7();
        var designer = Guid.CreateVersion7();
        var qa = Guid.CreateVersion7();

        using var first = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { Row(developer, "Desarrollador", 120_000m), Row(designer, "Diseñador", 90_000m) },
        });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var afterFirst = await RolesOfAsync(first);
        Assert.Equal([developer, designer], afterFirst.Select(role => role.Id));
        Assert.Equal([120_000m, 90_000m], afterFirst.Select(role => role.HourlyRate));
        Assert.Equal(Shape(afterFirst), Shape(await GetRolesAsync(manager)));

        var secondBody = new
        {
            roles = new[] { Row(designer, "Diseñadora UX", 95_000m), Row(developer, "Desarrollador", 120_000m, archived: true), Row(qa, "QA", 70_000m) },
        };
        using var second = await SendAsync(manager, HttpMethod.Put, RolesUrl(), secondBody, "projects_roles_put_saved.json");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var afterSecond = await RolesOfAsync(second);
        Assert.Equal([designer, developer, qa], afterSecond.Select(role => role.Id));
        Assert.Equal(["Diseñadora UX", "Desarrollador", "QA"], afterSecond.Select(role => role.Name));
        Assert.Equal([95_000m, 120_000m, 70_000m], afterSecond.Select(role => role.HourlyRate));
        Assert.Equal([false, true, false], afterSecond.Select(role => role.Archived));
        Assert.Equal(Shape(afterSecond), Shape(await GetRolesAsync(manager)));

        using var third = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { Row(designer, "Diseñadora UX", 95_000m), Row(developer, "Desarrollador", 120_000m), Row(qa, "QA", 70_000m) },
        });
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        var afterThird = await RolesOfAsync(third);
        Assert.Equal([false, false, false], afterThird.Select(role => role.Archived));
        Assert.Equal(Shape(afterThird), Shape(await GetRolesAsync(manager)));

        Assert.Equal(3, await CountAuditEntriesAsync(factory, "projects.roles.replaced", TenantId));
    }

    [Fact]
    public async Task AnEmptyNameIs422WithTheRowKey()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager,
            HttpMethod.Put,
            RolesUrl(),
            new { roles = new[] { Row(Guid.CreateVersion7(), "Desarrollador", 120_000m), Row(Guid.CreateVersion7(), "", 90_000m) } },
            "projects_roles_name_required.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["Escribe el nombre del rol."], errors["roles[1].name"]);
        Assert.Empty(await GetRolesAsync(manager));
    }

    [Fact]
    public async Task ARepeatedNameIgnoringCaseIs422NameTaken()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var saved = Guid.CreateVersion7();
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(saved, "Diseñador", 90_000m) } });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        using var response = await SendAsync(
            manager,
            HttpMethod.Put,
            RolesUrl(),
            new
            {
                roles = new[]
                {
                    Row(saved, "Diseñador", 90_000m),
                    Row(Guid.CreateVersion7(), "Desarrollador", 120_000m),
                    Row(Guid.CreateVersion7(), "DESARROLLADOR", 100_000m),
                },
            },
            "projects_roles_name_taken.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.role.name_taken", code);
        Assert.Contains("roles[2].name", errors.Keys);
        var stored = await GetRolesAsync(manager);
        var only = Assert.Single(stored);
        Assert.Equal("Diseñador", only.Name);
    }

    [Fact]
    public async Task ASavedRoleMissingFromTheBodyIs422OnRoles()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var developer = Guid.CreateVersion7();
        var designer = Guid.CreateVersion7();
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { Row(developer, "Desarrollador", 120_000m), Row(designer, "Diseñador", 90_000m) },
        });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        using var response = await SendAsync(
            manager,
            HttpMethod.Put,
            RolesUrl(),
            new { roles = new[] { Row(developer, "Desarrollador", 120_000m) } },
            "projects_roles_missing_saved_role.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Contains("roles", errors.Keys);
        Assert.Equal([developer, designer], (await GetRolesAsync(manager)).Select(role => role.Id));
    }

    [Fact]
    public async Task AnIdOfAnotherTenantsRoleIs422OnRoles()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        using var manager = CreateManager(factory);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage);
        var foreignId = Guid.CreateVersion7();
        using var foreign = await SendAsync(
            outsider, HttpMethod.Put, RolesUrl(OtherTenantId), new { roles = new[] { Row(foreignId, "Diseñador", 90_000m) } });
        Assert.Equal(HttpStatusCode.OK, foreign.StatusCode);

        using var response = await SendAsync(
            manager, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(foreignId, "Desarrollador", 120_000m) } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Contains("roles", errors.Keys);
        Assert.Empty(await GetRolesAsync(manager));
        Assert.Equal("Diseñador", Assert.Single(await RolesOfAsync(await outsider.GetAsync(RolesUrl(OtherTenantId), Ct))).Name);
    }

    [Fact]
    public async Task WithOnlyReadTheRolesHaveNoRate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var reader = CreateReader(factory);
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { Row(Guid.CreateVersion7(), "Desarrollador", 120_000m), Row(Guid.CreateVersion7(), "Diseñador", 90_000m, archived: true) },
        });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        using var response = await SendAsync(reader, HttpMethod.Get, RolesUrl(), evidenceFile: "projects_roles_read_without_rate.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var roles = await RolesOfAsync(response);
        Assert.Equal(["Desarrollador", "Diseñador"], roles.Select(role => role.Name));
        Assert.All(roles, role =>
        {
            Assert.Null(role.HourlyRate);
            Assert.Null(role.Rates);
            Assert.Equal(0, role.QuotationCount);
        });
        // La tarifa no viaja ni como cero: el campo sale null en el cuerpo.
        Assert.DoesNotContain("120000", await BodyAsync(response), StringComparison.Ordinal);

        using var write = await SendAsync(reader, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(Guid.CreateVersion7(), "Intruso", 1m) } });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal(["Desarrollador", "Diseñador"], (await GetRolesAsync(manager)).Select(role => role.Name));
    }

    [Fact]
    public async Task PutWithRatesStoresOneRatePerCurrencyAndTheListReturnsThemInCatalogOrder()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var developer = Guid.CreateVersion7();

        using var saved = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { RatesRow(developer, "Desarrollador", ("USD", 35m), ("COP", 120_000m)) },
        });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var role = Assert.Single(await RolesOfAsync(saved));
        // hourlyRate es la tarifa de la moneda de la empresa (COP en la siembra), y rates sale en el orden del catálogo aunque llegó al revés.
        Assert.Equal(120_000m, role.HourlyRate);
        Assert.Equal([("COP", 120_000m), ("USD", 35m)], RatesOf(role));
        Assert.Equal(Shape([role]), Shape(await GetRolesAsync(manager)));
        Assert.Equal(
            "COP|120000.00|{\"USD\": 35}",
            await ScalarAsync(factory, $"SELECT currency || '|' || hourly_rate::text || '|' || other_rates::text FROM projects.roles WHERE id = '{developer}'"));
    }

    // A-4: la pantalla de hoy manda hourlyRate sin rates. Guardar desde ella cambia sólo la tarifa de la moneda de la empresa.
    [Fact]
    public async Task ASaveWithoutRatesChangesOnlyTheTenantCurrencyRateAndKeepsTheOtherCurrencies()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var developer = Guid.CreateVersion7();
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { RatesRow(developer, "Desarrollador", ("COP", 120_000m), ("USD", 35m)) },
        });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        using var saved = await SendAsync(
            manager, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(developer, "Desarrollador", 130_000m) } });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var role = Assert.Single(await RolesOfAsync(saved));
        Assert.Equal(130_000m, role.HourlyRate);
        Assert.Equal([("COP", 130_000m), ("USD", 35m)], RatesOf(role));
        Assert.Equal([("COP", 130_000m), ("USD", 35m)], RatesOf(Assert.Single(await GetRolesAsync(manager))));
    }

    // A-3: la empresa cambia de moneda. La tarifa escrita en pesos no se vuelve dólares: la de la empresa queda vacía y la de pesos sigue de pesos.
    [Fact]
    public async Task ChangingTheTenantCurrencyDoesNotTurnAPesoRateIntoDollars()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var developer = Guid.CreateVersion7();
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(developer, "Desarrollador", 120_000m) } });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        await ProjectsQuotationSeed.ExecuteSqlAsync(factory, $"UPDATE tenancy.tenants SET default_currency = 'USD' WHERE id = '{TenantId}'");

        var role = Assert.Single(await GetRolesAsync(manager));
        Assert.Null(role.HourlyRate);
        Assert.Equal([("COP", 120_000m)], RatesOf(role));
        Assert.Equal(
            "120000.00",
            await ScalarAsync(factory, $"SELECT hourly_rate::text FROM projects.roles WHERE id = '{developer}'"));

        // Escribir la tarifa en dólares desde la pantalla de hoy la agrega y conserva la de pesos.
        using var saved = await SendAsync(
            manager, HttpMethod.Put, RolesUrl(), new { roles = new[] { Row(developer, "Desarrollador", 35m) } });
        var after = Assert.Single(await RolesOfAsync(saved));
        Assert.Equal(35m, after.HourlyRate);
        Assert.Equal([("COP", 120_000m), ("USD", 35m)], RatesOf(after));
    }

    [Fact]
    public async Task RatesOutOfShapeAre422OnTheirOwnFieldAndNothingIsSaved()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);

        using var response = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[]
            {
                RatesRow(Guid.CreateVersion7(), "Desarrollador", ("XXX", 1m), ("USD", 35m), ("USD", 40m), ("COP", -1m)),
                RatesRow(Guid.CreateVersion7(), "Diseñador"),
            },
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["Elige una moneda disponible."], errors["roles[0].rates[0].currency"]);
        Assert.Equal(["Esa moneda ya tiene una tarifa."], errors["roles[0].rates[2].currency"]);
        Assert.Equal(["La tarifa no puede ser negativa."], errors["roles[0].rates[3].hourlyRate"]);
        Assert.Equal(["Escribe al menos una tarifa."], errors["roles[1].rates"]);
        Assert.Empty(await GetRolesAsync(manager));
    }

    [Fact]
    public async Task WithOnlyReadNoRatePerCurrencyTravelsEither()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var reader = CreateReader(factory);
        using var seed = await SendAsync(manager, HttpMethod.Put, RolesUrl(), new
        {
            roles = new[] { RatesRow(Guid.CreateVersion7(), "Desarrollador", ("COP", 120_000m), ("USD", 35m)) },
        });
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);

        using var response = await SendAsync(reader, HttpMethod.Get, RolesUrl());

        var role = Assert.Single(await RolesOfAsync(response));
        Assert.Null(role.HourlyRate);
        Assert.Null(role.Rates);
        var body = await BodyAsync(response);
        Assert.DoesNotContain("120000", body, StringComparison.Ordinal);
        Assert.DoesNotContain("35", body, StringComparison.Ordinal);
    }

    private static async Task<string> ScalarAsync(QepApiFactory factory, string sql)
    {
        await using var connection = new NpgsqlConnection(
            factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase"));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
