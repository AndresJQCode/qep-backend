using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19, pasos 7 a 9: la lista, el tablero y el alcance cotizado. Los esperados son los literales del seed de
/// <see cref="ProjectsQuotationSeed"/>.</summary>
public sealed class ProjectsReadApiTests
{
    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Crea el proyecto de la cotización con «Walter Trabajador» como responsable y devuelve el tablero tal como respondió.</summary>
    private static async Task<JsonElement> CreateProjectAsync(HttpClient manager, Setup setup, Guid? quotationId = null)
    {
        using var response = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId = quotationId ?? setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        return await JsonOfAsync(response, HttpStatusCode.Created);
    }

    [Fact]
    public async Task TheListShowsTheProjectAndTheApprovedQuotationsWithoutProject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var second = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveAsync(factory, second.Id);
        var draft = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await CreateProjectAsync(manager, setup);

        using var response = await SendAsync(manager, HttpMethod.Get, ProjectsUrl(), evidenceFile: "projects_list_manager.json");

        var body = await JsonOfAsync(response);
        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal("Portal de pacientes", item.GetProperty("name").GetString());
        Assert.Equal("Verde Esencial S.A.S.", item.GetProperty("customerName").GetString());
        Assert.Equal(setup.Quotation.Id, item.GetProperty("quotationId").GetGuid());
        Assert.Equal(setup.Quotation.Number, item.GetProperty("quotationNumber").GetString());
        Assert.Equal("Walter Trabajador", item.GetProperty("responsibleName").GetString());
        Assert.Equal("Active", item.GetProperty("status").GetString());
        Assert.Equal(0, item.GetProperty("storiesDone").GetInt32());
        Assert.Equal(4, item.GetProperty("storiesTotal").GetInt32());
        Assert.Equal(2, item.GetProperty("epicsTotal").GetInt32());
        // Sólo la segunda aprobada: ni la que ya tiene proyecto ni la que sigue en borrador.
        var waiting = Assert.Single(body.GetProperty("quotationsWithoutProject").EnumerateArray());
        Assert.Equal(second.Id, waiting.GetProperty("id").GetGuid());
        Assert.Equal(second.Number, waiting.GetProperty("number").GetString());
        Assert.Equal("Portal de pacientes", waiting.GetProperty("name").GetString());
        Assert.Equal("Verde Esencial S.A.S.", waiting.GetProperty("customerName").GetString());
        Assert.NotEqual(draft.Id, waiting.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task AReaderGetsNullQuotationsWithoutProject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, ProjectsUrl(), evidenceFile: "projects_list_reader.json");

        var body = await JsonOfAsync(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("quotationsWithoutProject").ValueKind);
        Assert.Empty(body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task TheListFiltersByStatusAndSearchesByProjectOrCustomerName()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        await CreateProjectAsync(manager, setup);

        async Task<int> CountAsync(string query)
        {
            using var response = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}?{query}");
            return (await JsonOfAsync(response)).GetProperty("items").GetArrayLength();
        }

        Assert.Equal(0, await CountAsync("status=Paused"));
        Assert.Equal(1, await CountAsync("status=Active"));
        Assert.Equal(1, await CountAsync("status=active"));
        Assert.Equal(1, await CountAsync("q=esencial"));
        Assert.Equal(1, await CountAsync("q=pacientes"));
        Assert.Equal(0, await CountAsync("q=zzz"));
        // Sin comodines: el «%» se busca como el carácter, no como «cualquier cosa».
        Assert.Equal(0, await CountAsync("q=%25"));
        using var invalid = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}?status=Archived");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var (code, errors) = await ProblemOfAsync(invalid);
        Assert.Equal("validation.failed", code);
        Assert.Contains("status", errors.Keys);
    }

    [Fact]
    public async Task TheListNeedsProjectsRead()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateClient(factory, SubjectId, TenantId);

        using var response = await SendAsync(client, HttpMethod.Get, ProjectsUrl());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
