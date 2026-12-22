using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Tarjeta 643: el <c>PUT</c> de una historia completa o cambia su tipo de servicio. Los esperados son los literales del seed
/// («Desarrollo», «Soporte», «Capacitación»), no lo que calcula el código.</summary>
public sealed class ProjectStoryServiceTypeApiTests
{
    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    /// <summary>El cuerpo de un <c>PUT</c> que reenvía lo que el detalle mostró (título y épica) y, si se pide, el tipo de servicio.</summary>
    private static object EditBody(JsonElement detail, Guid? serviceTypeId) => new
    {
        title = detail.GetProperty("title").GetString(),
        description = (string?)null,
        assigneeMemberId = (Guid?)null,
        epicId = detail.GetProperty("epicId").ValueKind == JsonValueKind.Null ? (Guid?)null : detail.GetProperty("epicId").GetGuid(),
        dueDate = (string?)null,
        criteria = Array.Empty<object>(),
        serviceTypeId,
    };

    /// <summary>El cuerpo del frontend anterior: sin el campo del tipo.</summary>
    private static object OldBody(JsonElement detail) => new
    {
        title = detail.GetProperty("title").GetString(),
        description = (string?)null,
        assigneeMemberId = (Guid?)null,
        epicId = (Guid?)null,
        dueDate = (string?)null,
        criteria = Array.Empty<object>(),
    };

    private static async Task<JsonElement> GetAsync(HttpClient client, string url)
    {
        using var response = await SendAsync(client, HttpMethod.Get, url);
        return await JsonOfAsync(response);
    }

    [Fact]
    public async Task AnOldBlankStoryWithoutServiceTypeOpensAndIsCompleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        var development = await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
        using var lina = CreateManagerMemberClient(factory, members.Lead);
        using var worker = CreateWorkerClient(factory, members.Worker);
        using var created = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories", new { title = "Ajustar el formulario de citas", serviceTypeId = development },
            ifMatch: "\"1\"");
        var storyId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        // Ninguna ruta deja ya una historia sin tipo: la vieja se simula por SQL.
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET service_type_id = NULL WHERE id = '{storyId}'");
        var url = $"{ProjectsUrl()}/{projectId}/stories/{storyId}";

        var old = await GetAsync(worker, url);
        using var oldBody = await SendAsync(worker, HttpMethod.Put, url, OldBody(old), ifMatch: "\"2\"");
        var afterOldBody = await JsonOfAsync(oldBody);
        using var completed = await SendAsync(
            worker, HttpMethod.Put, url, EditBody(afterOldBody, development), "projects_story_service_type_completed.json", "\"2\"");

        Assert.Equal(JsonValueKind.Null, old.GetProperty("serviceTypeId").ValueKind);
        Assert.Equal(JsonValueKind.Null, old.GetProperty("serviceTypeName").ValueKind);
        Assert.Equal(JsonValueKind.Null, afterOldBody.GetProperty("serviceTypeId").ValueKind);
        var story = await JsonOfAsync(completed);
        Assert.Equal(development, story.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal("Desarrollo", story.GetProperty("serviceTypeName").GetString());
        Assert.Equal("\"3\"", completed.Headers.ETag?.Tag);
        var reopened = await GetAsync(worker, url);
        Assert.Equal(development, reopened.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal("Desarrollo", reopened.GetProperty("serviceTypeName").GetString());
    }

    [Fact]
    public async Task AQuotedStoryWithoutServiceTypeIsCompletedOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        var plan = SeedPlan(setup.Members.Advisor.MembershipId);
        var untyped = plan.Scope with
        {
            Items = [.. plan.Scope.Items.Select(item => item with { ServiceTypeId = null })],
        };
        await SetPlanAsync(factory, setup.Quotation.Id, plan with { Scope = untyped });
        var development = await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
        var support = await SeedServiceTypeAsync(factory, "Soporte", "Soporte mensual", "SRV-SOP");
        using var manager = CreateManager(factory);
        using var projectResponse = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(projectResponse, HttpStatusCode.Created);
        var projectId = board.GetProperty("id").GetGuid();
        var trainingId = board.GetProperty("stories").EnumerateArray()
            .Single(story => story.GetProperty("title").GetString() == "Capacitación").GetProperty("id").GetGuid();
        using var worker = CreateWorkerClient(factory, setup.Members.Worker);
        var url = $"{ProjectsUrl()}/{projectId}/stories/{trainingId}";
        var before = await GetAsync(worker, url);

        using var first = await SendAsync(worker, HttpMethod.Put, url, EditBody(before, development), ifMatch: "\"1\"");
        var completed = await JsonOfAsync(first);
        using var same = await SendAsync(worker, HttpMethod.Put, url, EditBody(completed, development), ifMatch: "\"2\"");
        var unchanged = await JsonOfAsync(same);
        using var other = await SendAsync(worker, HttpMethod.Put, url, EditBody(completed, support), ifMatch: "\"2\"");

        Assert.Equal(development, completed.GetProperty("serviceTypeId").GetGuid());
        Assert.Equal("Desarrollo", completed.GetProperty("serviceTypeName").GetString());
        // La foto del alcance aprobado no cambia al completar el tipo.
        Assert.Equal(JsonValueKind.Null, completed.GetProperty("quotedItem").GetProperty("serviceTypeName").ValueKind);
        Assert.Equal(2, completed.GetProperty("version").GetInt64());
        Assert.Equal("\"2\"", same.Headers.ETag?.Tag);
        Assert.Equal(2, unchanged.GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, other.StatusCode);
        Assert.Equal("projects.story.from_quoted_scope", (await ProblemOfAsync(other)).Code);
        Assert.Equal(development, (await GetAsync(worker, url)).GetProperty("serviceTypeId").GetGuid());
    }

    [Fact]
    public async Task ATypedQuotedStoryIsFromQuotedScope()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var opened = await OpenedBoard.OpenAsync(factory);
        var support = await SeedServiceTypeAsync(factory, "Soporte", "Soporte mensual", "SRV-SOP");
        using var worker = CreateWorkerClient(factory, opened.Setup.Members.Worker);
        var detail = await GetAsync(worker, opened.StoryUrl("HU-1"));

        using var response = await SendAsync(
            worker, HttpMethod.Put, opened.StoryUrl("HU-1"), EditBody(detail, support), "projects_story_update_from_quoted_scope.json", "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.story.from_quoted_scope", code);
        Assert.Equal(["serviceTypeId"], errors.Keys);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        Assert.Equal(1, (await opened.GetBoardAsync(lina)).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task AServiceTypeOfAnotherTenantIs422WhenCompleting()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var members = await SeedMembersAsync(factory);
        var projectId = await InsertBlankProjectAsync(factory, members.Worker.MembershipId);
        var development = await SeedServiceTypeAsync(factory, "Desarrollo", "Desarrollo a la medida", "SRV-DEV");
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId,
            ProjectsPermissions.Read, ProjectsPermissions.Manage, "catalog.product.read", "catalog.product.manage");
        var otherProduct = await CreateCatalogProductAsync(outsider, "Desarrollo ajeno", "SRV-AJE", "Service", tenantId: OtherTenantId);
        using var otherType = await SendAsync(
            outsider, HttpMethod.Post, $"{ProjectsUrl(OtherTenantId)}/service-types",
            new { name = "Ajeno", variantId = otherProduct.Variants[0].Id, isDefault = false });
        Assert.Equal(HttpStatusCode.Created, otherType.StatusCode);
        var foreignId = JsonDocument.Parse(await BodyAsync(otherType)).RootElement.GetProperty("id").GetGuid();
        using var lina = CreateManagerMemberClient(factory, members.Lead);
        using var worker = CreateWorkerClient(factory, members.Worker);
        using var created = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/stories", new { title = "Ajustar el formulario de citas", serviceTypeId = development },
            ifMatch: "\"1\"");
        var storyId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ExecuteSqlAsync(factory, $"UPDATE projects.project_stories SET service_type_id = NULL WHERE id = '{storyId}'");
        var url = $"{ProjectsUrl()}/{projectId}/stories/{storyId}";
        var detail = await GetAsync(worker, url);

        using var response = await SendAsync(
            worker, HttpMethod.Put, url, EditBody(detail, foreignId), "projects_story_update_service_type_not_found.json", "\"2\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.story.service_type_not_found", code);
        Assert.Equal(["serviceTypeId"], errors.Keys);
        Assert.Equal(JsonValueKind.Null, (await GetAsync(worker, url)).GetProperty("serviceTypeId").ValueKind);
    }
}
