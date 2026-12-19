using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19, pasos 5 y 6: la vista previa y la creación del proyecto desde la cotización aprobada. Los esperados son los
/// literales del seed de <see cref="ProjectsQuotationSeed"/>, no lo que calcula el código.</summary>
public sealed class ProjectsFromQuotationApiTests
{
    private static string Preview(Guid quotationId) => $"{ProjectsUrl()}/quotations/{quotationId}/project-preview";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task ThePreviewShowsTheEpicsAndTheExcludedOptionalPhase()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager, HttpMethod.Get, Preview(setup.Quotation.Id), evidenceFile: "projects_project_preview.json");

        var body = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(setup.Quotation.Number, body.GetProperty("quotationNumber").GetString());
        Assert.Equal("Portal de pacientes", body.GetProperty("name").GetString());
        Assert.Equal("Verde Esencial S.A.S.", body.GetProperty("customerName").GetString());
        Assert.Equal(setup.Members.Lead.MembershipId, body.GetProperty("leadMemberId").GetGuid());
        var epics = body.GetProperty("epics").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil"], epics.Select(epic => epic.GetProperty("name").GetString()));
        Assert.Equal([DiscoveryPhase, MobilePhase], epics.Select(epic => epic.GetProperty("phaseId").GetGuid()));
        Assert.Equal(
            ["Talleres con el cliente", "Mapa de procesos"],
            epics[0].GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("title").GetString()));
        Assert.Equal(
            [WorkshopsItem, ProcessMapItem],
            epics[0].GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("itemId").GetGuid()));
        Assert.Equal(
            ["App iOS y Android"],
            epics[1].GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("title").GetString()));
        var excluded = Assert.Single(body.GetProperty("excludedOptionalPhases").EnumerateArray());
        Assert.Equal(IntegrationsPhase, excluded.GetProperty("phaseId").GetGuid());
        Assert.Equal("Integraciones", excluded.GetProperty("name").GetString());
    }

    [Fact]
    public async Task ThePreviewOfAMissingQuotationIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager, HttpMethod.Get, Preview(Guid.CreateVersion7()), evidenceFile: "projects_preview_quotation_not_found.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("projects.quotation.not_found", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task ThePreviewNeedsProjectsManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, Preview(Guid.CreateVersion7()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
