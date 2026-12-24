using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Tarjeta 575, D-3: el detalle de la cotización de proyecto trae el id del proyecto que nació de ella. Va en este proyecto de
/// pruebas porque aquí están la siembra de la cotización aprobada y la creación del proyecto. El esperado es el id que devuelve crear, no
/// lo que calcula el código.</summary>
public sealed class ProjectsQuotationDetailApiTests
{
    [Fact]
    public async Task TheQuotationDetailCarriesItsProjectIdOnceTheProjectExists()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        using var reader = CreateReader(factory);
        var detailUrl = $"{ProjectsUrl()}/quotations/{setup.Quotation.Id}";

        using var before = await SendAsync(
            reader, HttpMethod.Get, detailUrl, evidenceFile: "projects_quotation_detail_without_project.json");

        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var beforeBody = JsonDocument.Parse(await BodyAsync(before)).RootElement;
        // Viaja presente y nulo, no omitido.
        Assert.Equal(JsonValueKind.Null, beforeBody.GetProperty("projectId").ValueKind);

        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var projectId = JsonDocument.Parse(await BodyAsync(created)).RootElement.GetProperty("id").GetGuid();

        using var after = await SendAsync(
            reader, HttpMethod.Get, detailUrl, evidenceFile: "projects_quotation_detail_project_id.json");

        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        var afterBody = JsonDocument.Parse(await BodyAsync(after)).RootElement;
        Assert.Equal(projectId, afterBody.GetProperty("projectId").GetGuid());
    }
}
