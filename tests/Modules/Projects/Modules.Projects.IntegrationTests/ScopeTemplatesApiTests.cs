using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Projects.Application;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-15, tarea 3.3: las plantillas de alcance por HTTP. Datos de seed: roles «Desarrollador» y «Diseñador» guardados por
/// <c>PUT /roles</c> y la plantilla «Tienda en línea».</summary>
public sealed class ScopeTemplatesApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");

    private static string TemplatesUrl(string tenantId = ProjectsApiHarness.TenantId) => $"{ProjectsUrl(tenantId)}/scope-templates";

    private static async Task SeedRolesAsync(HttpClient manager)
    {
        using var response = await SendAsync(manager, HttpMethod.Put, $"{ProjectsUrl()}/roles", new
        {
            roles = new[]
            {
                new { id = Developer, name = "Desarrollador", hourlyRate = 120_000m, archived = false },
                new { id = Designer, name = "Diseñador", hourlyRate = 90_000m, archived = false },
            },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static object StoreTemplate(string name = "Tienda en línea") => new
    {
        name,
        content = new
        {
            phases = new object[]
            {
                new
                {
                    name = "Descubrimiento",
                    optional = false,
                    items = new object[]
                    {
                        new { text = "Talleres", detail = (string?)null, estimates = new object[] { new { roleId = Developer, hours = 8m } } },
                        new { text = "Entrevistas", detail = "Con el equipo", estimates = new object[] { new { roleId = Developer, hours = 4m }, new { roleId = Designer, hours = 6.5m } } },
                    },
                },
                new
                {
                    name = "Construcción",
                    optional = true,
                    items = new object[] { new { text = "Tienda", detail = (string?)null, estimates = new object[] { new { roleId = Designer, hours = 40m } } } },
                },
            },
            items = new object[] { new { text = "Soporte", detail = (string?)null, estimates = Array.Empty<object>() } },
            assumptions = "El cliente aporta el contenido.",
            exclusions = "No incluye hosting.",
        },
    };

    private static async Task<(string? Code, Dictionary<string, string[]> Errors)> ProblemOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        var root = document.RootElement;
        var errors = new Dictionary<string, string[]>();
        if (root.TryGetProperty("errors", out var map))
        {
            foreach (var property in map.EnumerateObject())
            {
                errors[property.Name] = property.Value.EnumerateArray().Select(item => item.GetString()!).ToArray();
            }
        }

        return (root.TryGetProperty("code", out var code) ? code.GetString() : null, errors);
    }

    private static IEnumerable<string> PropertyNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (var name in PropertyNames(property.Value))
                    {
                        yield return name;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var name in PropertyNames(item))
                    {
                        yield return name;
                    }
                }

                break;
        }
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<JsonElement>(await BodyAsync(response));

    [Fact]
    public async Task CreatingATemplateReturnsItWithItsContent()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        await SeedRolesAsync(manager);

        using var created = await SendAsync(manager, HttpMethod.Post, TemplatesUrl(), StoreTemplate(), "projects_scope_template_created.json");

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonOfAsync(created);
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal("Tienda en línea", body.GetProperty("name").GetString());
        var content = body.GetProperty("content");
        Assert.Equal(2, content.GetProperty("phases").GetArrayLength());
        Assert.True(content.GetProperty("phases")[1].GetProperty("optional").GetBoolean());
        var interview = content.GetProperty("phases")[0].GetProperty("items")[1];
        Assert.Equal("Con el equipo", interview.GetProperty("detail").GetString());
        Assert.Equal(6.5m, interview.GetProperty("estimates")[1].GetProperty("hours").GetDecimal());
        Assert.Equal(Designer, interview.GetProperty("estimates")[1].GetProperty("roleId").GetGuid());
        Assert.Equal("Soporte", content.GetProperty("items")[0].GetProperty("text").GetString());
        Assert.Equal("No incluye hosting.", content.GetProperty("exclusions").GetString());

        using var read = await manager.GetAsync($"{TemplatesUrl()}/{id}", Ct);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(body.GetRawText(), (await JsonOfAsync(read)).GetRawText());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.scope_template.created", id.ToString()));
    }

    [Fact]
    public async Task TheListCarriesPhaseAndItemCountsAndNoPrices()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var reader = CreateReader(factory);
        await SeedRolesAsync(manager);
        using var created = await SendAsync(manager, HttpMethod.Post, TemplatesUrl(), StoreTemplate());
        var id = (await JsonOfAsync(created)).GetProperty("id").GetGuid();

        using var list = await SendAsync(reader, HttpMethod.Get, TemplatesUrl(), evidenceFile: "projects_scope_template_list.json");
        using var detail = await reader.GetAsync($"{TemplatesUrl()}/{id}", Ct);

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var rows = await JsonOfAsync(list);
        var row = Assert.Single(rows.EnumerateArray());
        Assert.Equal(id, row.GetProperty("id").GetGuid());
        Assert.Equal((2, 4), (row.GetProperty("phaseCount").GetInt32(), row.GetProperty("itemCount").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        foreach (var name in PropertyNames(rows).Concat(PropertyNames(await JsonOfAsync(detail))))
        {
            Assert.DoesNotContain("price", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("rate", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("amount", name, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task AnInvalidTemplateIs422WithItsPath()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        await SeedRolesAsync(manager);
        var zeroHours = new
        {
            name = "Tienda en línea",
            content = new
            {
                phases = new object[]
                {
                    new { name = "Descubrimiento", optional = false, items = new object[] { new { text = "Talleres", detail = (string?)null, estimates = new object[] { new { roleId = Developer, hours = 0m } } } } },
                },
                items = Array.Empty<object>(),
                assumptions = "",
                exclusions = "",
            },
        };
        var unknownRole = new
        {
            name = "Tienda en línea",
            content = new
            {
                phases = new object[]
                {
                    new { name = "Descubrimiento", optional = false, items = new object[] { new { text = "Talleres", detail = (string?)null, estimates = new object[] { new { roleId = Guid.CreateVersion7(), hours = 2m } } } } },
                },
                items = Array.Empty<object>(),
                assumptions = "",
                exclusions = "",
            },
        };

        using var hours = await SendAsync(manager, HttpMethod.Post, TemplatesUrl(), zeroHours, "projects_scope_template_invalid.json");
        using var role = await SendAsync(manager, HttpMethod.Post, TemplatesUrl(), unknownRole);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, hours.StatusCode);
        var (code, errors) = await ProblemOfAsync(hours);
        Assert.Equal("validation.failed", code);
        Assert.Contains("content.phases[0].items[0].estimates[0].hours", errors.Keys);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, role.StatusCode);
        var (roleCode, roleErrors) = await ProblemOfAsync(role);
        Assert.Equal("validation.failed", roleCode);
        Assert.Contains("content.phases[0].items[0].estimates[0].roleId", roleErrors.Keys);
        using var list = await manager.GetAsync(TemplatesUrl(), Ct);
        Assert.Empty((await JsonOfAsync(list)).EnumerateArray());
    }

    [Fact]
    public async Task UpdatingReplacesTheWholeTemplate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        await SeedRolesAsync(manager);
        using var created = await SendAsync(manager, HttpMethod.Post, TemplatesUrl(), StoreTemplate());
        var id = (await JsonOfAsync(created)).GetProperty("id").GetGuid();
        var replacement = new
        {
            name = "Tienda sencilla",
            content = new
            {
                phases = new object[]
                {
                    new { name = "Construcción", optional = false, items = new object[] { new { text = "Tienda", detail = (string?)null, estimates = new object[] { new { roleId = Designer, hours = 10m } } } } },
                },
                items = Array.Empty<object>(),
                assumptions = "",
                exclusions = "",
            },
        };

        using var updated = await SendAsync(manager, HttpMethod.Put, $"{TemplatesUrl()}/{id}", replacement);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var read = await manager.GetAsync($"{TemplatesUrl()}/{id}", Ct);
        var body = await JsonOfAsync(read);
        Assert.Equal("Tienda sencilla", body.GetProperty("name").GetString());
        var content = body.GetProperty("content");
        Assert.Equal(1, content.GetProperty("phases").GetArrayLength());
        Assert.Equal(0, content.GetProperty("items").GetArrayLength());
        Assert.Equal(string.Empty, content.GetProperty("assumptions").GetString());
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.scope_template.updated", id.ToString()));
    }

    [Fact]
    public async Task DeletingRemovesTheTemplate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        await SeedRolesAsync(manager);
        using var created = await SendAsync(manager, HttpMethod.Post, TemplatesUrl(), StoreTemplate());
        var id = (await JsonOfAsync(created)).GetProperty("id").GetGuid();

        using var deleted = await SendAsync(manager, HttpMethod.Delete, $"{TemplatesUrl()}/{id}", evidenceFile: "projects_scope_template_deleted.json");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var read = await manager.GetAsync($"{TemplatesUrl()}/{id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal("projects.scope_template.not_found", (await ProblemOfAsync(read)).Code);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.scope_template.deleted", id.ToString()));
    }

    [Fact]
    public async Task WithOnlyReadTemplatesAreReadableAndWritesAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var reader = CreateReader(factory);
        await SeedRolesAsync(manager);
        using var created = await SendAsync(manager, HttpMethod.Post, TemplatesUrl(), StoreTemplate());
        var id = (await JsonOfAsync(created)).GetProperty("id").GetGuid();

        using var list = await reader.GetAsync(TemplatesUrl(), Ct);
        using var detail = await reader.GetAsync($"{TemplatesUrl()}/{id}", Ct);
        using var post = await SendAsync(reader, HttpMethod.Post, TemplatesUrl(), StoreTemplate("Otra"));
        using var put = await SendAsync(reader, HttpMethod.Put, $"{TemplatesUrl()}/{id}", StoreTemplate("Otra"));
        using var delete = await SendAsync(reader, HttpMethod.Delete, $"{TemplatesUrl()}/{id}");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal(
            [HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden],
            [post.StatusCode, put.StatusCode, delete.StatusCode]);
        using var after = await manager.GetAsync($"{TemplatesUrl()}/{id}", Ct);
        Assert.Equal("Tienda en línea", (await JsonOfAsync(after)).GetProperty("name").GetString());
    }
}
