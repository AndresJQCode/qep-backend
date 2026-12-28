using System.Net;
using System.Text.Json;
using Modules.Projects.Application;
using Modules.Tenancy.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-15, tarea 1.5: el acceso al módulo por HTTP: otra empresa, módulo apagado y sin permiso.</summary>
public sealed class ProjectsAccessApiTests
{
    private static string RolesUrl(string tenantId = ProjectsApiHarness.TenantId) => $"{ProjectsUrl(tenantId)}/roles";

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static object OneRole() => new { roles = new[] { new { id = Guid.CreateVersion7(), name = "Intruso", hourlyRate = 1m, archived = false } } };

    private static object OneChange() => new { changes = new[] { new { storyId = Guid.CreateVersion7() } } };

    private static object NoDependencies() => new { dependsOnStoryIds = Array.Empty<Guid>() };

    private static object OneDelivery() => new { acceptedOn = "2026-01-15", acceptedByName = "Marta Ruiz" };

    private static string DeliveryUrl() => $"{ProjectsUrl()}/{Guid.CreateVersion7()}/epics/{Guid.CreateVersion7()}/delivery";

    private static string EndingUrl(string step) => $"{ProjectsUrl()}/{Guid.CreateVersion7()}/{step}";

    private static object OneClosing() => new { closedOn = "2026-01-15" };

    private static object OneCancel() => new { reason = "El cliente no sigue" };

    private static string DependenciesUrl() => $"{ProjectsUrl()}/{Guid.CreateVersion7()}/stories/{Guid.CreateVersion7()}/dependencies";

    private static object OneStart() => new { startsOn = "2026-12-24" };

    private static object OneCost() => new { hourlyCost = 1m, effectiveFrom = "2026-01-01" };

    [Fact]
    public async Task AnotherTenantInTheRouteIs403Never404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        // Quien opera en el otro tenant y apunta a la ruta de éste: 403, nunca 404.
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.Read, ProjectsPermissions.Manage);

        using var read = await SendAsync(outsider, HttpMethod.Get, RolesUrl(), evidenceFile: "projects_roles_other_tenant_forbidden.json");
        using var write = await SendAsync(outsider, HttpMethod.Put, RolesUrl(), OneRole());
        // Las dos rutas del costo (tarjeta 672), con el permiso de cobros del otro tenant.
        using var costOutsider = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);
        using var costs = await SendAsync(costOutsider, HttpMethod.Get, $"{RolesUrl()}/costs");
        using var cost = await SendAsync(costOutsider, HttpMethod.Put, $"{RolesUrl()}/{Guid.CreateVersion7()}/cost", OneCost());

        using var profitability = await SendAsync(costOutsider, HttpMethod.Get, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/profitability");
        using var schedule = await SendAsync(outsider, HttpMethod.Get, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule");
        // Guardar y proponer fechas (tarjeta 784).
        using var saveSchedule = await SendAsync(
            outsider, HttpMethod.Put, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule", OneChange(), ifMatch: "\"1\"");
        using var suggestion = await SendAsync(
            outsider, HttpMethod.Post, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule/suggest", OneStart());
        // Las dependencias y la vista previa (tarjeta 786).
        using var dependencies = await SendAsync(
            outsider, HttpMethod.Put, DependenciesUrl(), NoDependencies(), ifMatch: "\"1\"");
        using var preview = await SendAsync(
            outsider, HttpMethod.Post, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule/preview", OneChange());
        // La entrega de una fase y su reversión (tarjeta 802).
        using var delivery = await SendAsync(outsider, HttpMethod.Post, DeliveryUrl(), OneDelivery(), ifMatch: "\"1\"");
        using var revertDelivery = await SendAsync(outsider, HttpMethod.Delete, DeliveryUrl(), ifMatch: "\"1\"");
        // La línea base (tarjeta 788).
        using var baseline = await SendAsync(
            outsider, HttpMethod.Post, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule/baseline", ifMatch: "\"1\"");
        // Cerrar, cancelar y reabrir (tarjeta 804).
        using var close = await SendAsync(outsider, HttpMethod.Post, EndingUrl("close"), OneClosing(), ifMatch: "\"1\"");
        using var cancel = await SendAsync(outsider, HttpMethod.Post, EndingUrl("cancel"), OneCancel(), ifMatch: "\"1\"");
        using var reopen = await SendAsync(outsider, HttpMethod.Post, EndingUrl("reopen"), ifMatch: "\"1\"");

        foreach (var ending in new[] { close, cancel, reopen })
        {
            Assert.Equal(HttpStatusCode.Forbidden, ending.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(ending));
        }

        Assert.Equal(HttpStatusCode.Forbidden, delivery.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(delivery));
        Assert.Equal(HttpStatusCode.Forbidden, revertDelivery.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(revertDelivery));
        Assert.Equal(HttpStatusCode.Forbidden, dependencies.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(dependencies));
        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(preview));
        Assert.Equal(HttpStatusCode.Forbidden, baseline.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(baseline));
        Assert.Equal(HttpStatusCode.Forbidden, saveSchedule.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(saveSchedule));
        Assert.Equal(HttpStatusCode.Forbidden, suggestion.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(suggestion));
        Assert.Equal(HttpStatusCode.Forbidden, schedule.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(schedule));
        Assert.Equal(HttpStatusCode.Forbidden, profitability.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(profitability));
        Assert.Equal(HttpStatusCode.Forbidden, costs.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(costs));
        Assert.Equal(HttpStatusCode.Forbidden, cost.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(cost));
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(read));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(write));
    }

    [Fact]
    public async Task WithTheModuleOffEveryRouteIs403ModuleNotEnabled()
    {
        var (database, factory) = await OpenAsync(TenantModuleKeys.All.Where(key => key != TenantModuleKeys.Projects));
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);

        using var read = await SendAsync(manager, HttpMethod.Get, RolesUrl(), evidenceFile: "projects_module_not_enabled.json");
        using var write = await SendAsync(manager, HttpMethod.Put, RolesUrl(), OneRole());
        using var biller = CreateBillingClient(factory);
        using var costs = await SendAsync(biller, HttpMethod.Get, $"{RolesUrl()}/costs");
        using var cost = await SendAsync(biller, HttpMethod.Put, $"{RolesUrl()}/{Guid.CreateVersion7()}/cost", OneCost());

        using var profitability = await SendAsync(biller, HttpMethod.Get, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/profitability");
        using var schedule = await SendAsync(manager, HttpMethod.Get, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule");
        using var saveSchedule = await SendAsync(
            manager, HttpMethod.Put, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule", OneChange(), ifMatch: "\"1\"");
        using var suggestion = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule/suggest", OneStart());
        using var dependencies = await SendAsync(
            manager, HttpMethod.Put, DependenciesUrl(), NoDependencies(), ifMatch: "\"1\"");
        using var preview = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule/preview", OneChange());
        using var delivery = await SendAsync(manager, HttpMethod.Post, DeliveryUrl(), OneDelivery(), ifMatch: "\"1\"");
        using var revertDelivery = await SendAsync(manager, HttpMethod.Delete, DeliveryUrl(), ifMatch: "\"1\"");
        using var baseline = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/{Guid.CreateVersion7()}/schedule/baseline", ifMatch: "\"1\"");
        using var close = await SendAsync(manager, HttpMethod.Post, EndingUrl("close"), OneClosing(), ifMatch: "\"1\"");
        using var cancel = await SendAsync(manager, HttpMethod.Post, EndingUrl("cancel"), OneCancel(), ifMatch: "\"1\"");
        using var reopen = await SendAsync(manager, HttpMethod.Post, EndingUrl("reopen"), ifMatch: "\"1\"");

        foreach (var ending in new[] { close, cancel, reopen })
        {
            Assert.Equal(HttpStatusCode.Forbidden, ending.StatusCode);
            Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(ending));
        }

        Assert.Equal(HttpStatusCode.Forbidden, delivery.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(delivery));
        Assert.Equal(HttpStatusCode.Forbidden, revertDelivery.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(revertDelivery));
        Assert.Equal(HttpStatusCode.Forbidden, dependencies.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(dependencies));
        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(preview));
        Assert.Equal(HttpStatusCode.Forbidden, baseline.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(baseline));
        Assert.Equal(HttpStatusCode.Forbidden, saveSchedule.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(saveSchedule));
        Assert.Equal(HttpStatusCode.Forbidden, suggestion.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(suggestion));
        Assert.Equal(HttpStatusCode.Forbidden, schedule.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(schedule));
        Assert.Equal(HttpStatusCode.Forbidden, profitability.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(profitability));
        Assert.Equal(HttpStatusCode.Forbidden, costs.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(costs));
        Assert.Equal(HttpStatusCode.Forbidden, cost.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(cost));
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(read));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal("tenancy.module_not_enabled", await CodeOfAsync(write));
    }

    [Fact]
    public async Task WithoutAnyProjectsPermissionTheRolesAre403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        // Con permisos de otro módulo, pero sin projects.read: la política frena antes del handler.
        using var client = CreateClient(factory, SubjectId, ProjectsApiHarness.TenantId, "tenancy.settings.read");

        using var read = await client.GetAsync(RolesUrl(), TestContext.Current.CancellationToken);
        using var write = await SendAsync(client, HttpMethod.Put, RolesUrl(), OneRole());

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }
}
