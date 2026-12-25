using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Support.Application;
using Modules.Tenancy.Domain;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Duplicar una cotización de proyecto por HTTP (spec 794), contra Postgres real. Datos de seed del harness y textos inventados.
/// </summary>
public sealed class DuplicateProjectQuotationApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private async Task<Setup> NewTenantAsync() =>
        await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static string UrlOf(Setup setup, Guid quotationId) => $"{QuotationsOf(setup.TenantId)}/{quotationId}";

    private static object Body(Guid? clientRequestId, Guid? customerId = null, string? name = null) =>
        new { clientRequestId, customerId, name };

    private static Task<HttpResponseMessage> DuplicateAsync(
        Setup setup, Guid quotationId, object body, HttpClient? client = null) =>
        SendAsync(client ?? setup.Manager, HttpMethod.Post, $"{UrlOf(setup, quotationId)}/duplicate", body);

    private static async Task<ProjectQuotationDto> CopyOfAsync(Setup setup, Guid quotationId, Guid? clientRequestId = null)
    {
        using var response = await DuplicateAsync(setup, quotationId, Body(clientRequestId ?? Guid.CreateVersion7()));
        return await ReadAsync(response, HttpStatusCode.Created);
    }

    private static async Task<ProjectQuotationDto> DetailAsync(Setup setup, Guid quotationId)
    {
        using var response = await SendAsync(setup.Manager, HttpMethod.Get, UrlOf(setup, quotationId));
        return await ReadAsync(response, HttpStatusCode.OK);
    }

    private static int SequenceOf(ProjectQuotationDto quotation) =>
        int.Parse(quotation.QuotationNumber[(quotation.QuotationNumber.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    // Los nombres, textos y horas por rol del alcance, sin ids: lo que la copia tiene que repetir.
    private static string ScopeContent(ProjectQuotationDto quotation)
    {
        static object Item(ProjectPlanItemDto item) => new
        {
            item.Text,
            item.Detail,
            Hours = item.Estimates.Select(estimate => new { estimate.RoleId, estimate.Hours }),
        };

        return JsonSerializer.Serialize(new
        {
            Phases = quotation.Scope.Phases.Select(phase => new { phase.Name, phase.Optional, Items = phase.Items.Select(Item) }),
            Items = quotation.Scope.Items.Select(Item),
            quotation.Scope.Assumptions,
            quotation.Scope.Exclusions,
        });
    }

    private static List<Guid> ScopeIds(ProjectQuotationDto quotation) =>
        quotation.Scope.Phases.Select(phase => phase.Id)
            .Concat(quotation.Scope.Phases.SelectMany(phase => phase.Items).Concat(quotation.Scope.Items).Select(item => item.Id))
            .ToList();

    [Fact]
    public async Task DuplicatingReturns201WithItsETagAndLocation()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var original = await InPricingAsync(setup);

        using var response = await DuplicateAsync(setup, original.Id, Body(Guid.CreateVersion7()));

        var copy = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal("\"1\"", response.Headers.ETag?.Tag);
        Assert.EndsWith($"/projects/quotations/{copy.Id}", response.Headers.Location?.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.NotEqual(original.QuotationNumber, copy.QuotationNumber);
        Assert.Equal(("Estimating", "Draft", 1L), (copy.Stage, copy.Status, copy.Version));
        Assert.Equal(ScopeContent(original), ScopeContent(copy));
        Assert.Empty(ScopeIds(copy).Intersect(ScopeIds(original)));
        Assert.Equal(ScopeIds(original).Count, ScopeIds(copy).Count);
        Assert.Equal(Json(copy), Json(await DetailAsync(setup, copy.Id)));
    }

    [Fact]
    public async Task TheOriginalIsTheSameAfterEditingTheCopy()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var original = await InPricingAsync(setup);
        var before = Json(await DetailAsync(setup, original.Id));
        var copy = await CopyOfAsync(setup, original.Id);

        using var saved = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{UrlOf(setup, copy.Id)}/scope",
            new { phases = Array.Empty<object>(), items = Array.Empty<object>(), assumptions = "Otros", exclusions = "" },
            ifMatch: "1");
        await ReadAsync(saved, HttpStatusCode.OK);

        Assert.Equal(before, Json(await DetailAsync(setup, original.Id)));
    }

    [Fact]
    public async Task AVoidedOrApprovedQuotationCanBeDuplicated()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var draft = await InPricingAsync(setup);
        using var voidResponse = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{UrlOf(setup, draft.Id)}/void",
            ifMatch: draft.Version.ToString(CultureInfo.InvariantCulture));
        var voided = await ReadAsync(voidResponse, HttpStatusCode.OK);
        var ready = await ReadyAsync(setup);
        using var approveResponse = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{UrlOf(setup, ready.Id)}/approve",
            new { approvedOn = InDays(0), channel = "Meeting", acceptedOptionalPhaseIds = Array.Empty<Guid>() },
            ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));
        var approved = await ReadAsync(approveResponse, HttpStatusCode.OK);

        foreach (var original in new[] { voided, approved })
        {
            Assert.Contains("Duplicate", original.AllowedActions);
            var copy = await CopyOfAsync(setup, original.Id);
            Assert.Equal(("Estimating", "Draft"), (copy.Stage, copy.Status));
        }
    }

    [Fact]
    public async Task TwoRequestsAtOnceLeaveOneCopy()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var original = await InPricingAsync(setup);
        var key = Guid.CreateVersion7();

        var copies = await Task.WhenAll(CopyOfAsync(setup, original.Id, key), CopyOfAsync(setup, original.Id, key));

        Assert.Equal(copies[0].Id, copies[1].Id);
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            var externalKey = $"project-duplicate:{original.Id}:{key}";
            Assert.Equal(1, await dbContext.Quotations.CountAsync(value => value.ExternalKey == externalKey, Ct));
        }

        // El consecutivo de la petición que perdió volvió atrás: la siguiente toma el número que sigue.
        var next = await CopyOfAsync(setup, original.Id);
        Assert.Equal(SequenceOf(copies[0]) + 1, SequenceOf(next));
    }

    [Fact]
    public async Task ErrorsNameTheirField()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var original = await InPricingAsync(setup);
        var other = await ProjectPricingSupport.SetUpAsync(setup.Factory);
        using var ___ = other.Manager;
        using var ____ = other.Estimator;

        using var foreignClient = await DuplicateAsync(setup, original.Id, Body(Guid.CreateVersion7(), other.ClientId));
        using var withoutKey = await DuplicateAsync(setup, original.Id, Body(null));
        await DeactivateCustomerAsync(setup.Manager, setup.TenantId, setup.ClientId);
        using var inactive = await DuplicateAsync(setup, original.Id, Body(Guid.CreateVersion7()));

        foreach (var (response, code, field) in new[]
        {
            (foreignClient, "quotation.quotation.client_not_found", "customerId"),
            (withoutKey, "validation.failed", "clientRequestId"),
            (inactive, "quotation.quotation.client_inactive", "customerId"),
        })
        {
            var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, code);
            Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        }
    }

    [Fact]
    public async Task AnotherTenantIs403AndAStandardQuotationIs404()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var original = await InPricingAsync(setup, submit: false);
        var standard = await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId);

        using var otherTenant = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(Guid.CreateVersion7())}/{original.Id}/duplicate",
            Body(Guid.CreateVersion7()));
        using var onlyRead = await DuplicateAsync(setup, original.Id, Body(Guid.CreateVersion7()), setup.Estimator);
        using var notAPlan = await DuplicateAsync(setup, standard.Id, Body(Guid.CreateVersion7()));

        await ProblemAsync(otherTenant, HttpStatusCode.Forbidden, "authorization.denied");
        Assert.Equal(HttpStatusCode.Forbidden, onlyRead.StatusCode);
        await ProblemAsync(notAPlan, HttpStatusCode.NotFound, "quotation.quotation.not_found");
    }

    [Fact]
    public async Task NothingElseIsCopied()
    {
        var setup = await NewTenantAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        await EnableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Support);
        await SendProjectQuotationApiTests.SetClientEmailAsync(setup);
        var original = await InPricingAsync(setup, submit: false);
        // Quien recibe la tarea tiene que poder usar tareas, además de trabajar en proyectos.
        await SeedCustomRoleAsync(
            setup.Factory, setup.TenantId, "task-reader", "Tareas y proyectos", SupportPermissions.TaskUse,
            QuotationsPermissions.ProjectRead, Modules.Projects.Application.ProjectsPermissions.Work);
        var (assigneeId, _) = await SeedMemberAsync(setup.Factory, setup.TenantId, "Tomás Rueda", roles: ["task-reader"]);
        using var comment = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{UrlOf(setup, original.Id)}/comments",
            new { text = "Revisar el alcance con el cliente.", fileIds = Array.Empty<Guid>() });
        Assert.Equal(HttpStatusCode.Created, comment.StatusCode);
        using var task = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{UrlOf(setup, original.Id)}/tasks",
            ProjectQuotationTasksApiTests.TaskBody(Guid.CreateVersion7(), assigneeId, isEstimation: true));
        await JsonOfAsync(task, HttpStatusCode.Created);
        // El original llega hasta enviado, para que tenga enlace de aprobación.
        var assigned = await DetailAsync(setup, original.Id);
        using var scope = await SendAsync(
            setup.Manager, HttpMethod.Put, $"{UrlOf(setup, original.Id)}/scope", setup.Prototype.ScopeBody(),
            ifMatch: assigned.Version.ToString(CultureInfo.InvariantCulture));
        var scoped = await ReadAsync(scope, HttpStatusCode.OK);
        using var submit = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{UrlOf(setup, original.Id)}/submit-scope",
            ifMatch: scoped.Version.ToString(CultureInfo.InvariantCulture));
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var priced = await SavePricingAsync(
            setup,
            await ReadAsync(submit, HttpStatusCode.OK),
            setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30)));
        using var readyResponse = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{UrlOf(setup, original.Id)}/ready",
            ifMatch: priced.Version.ToString(CultureInfo.InvariantCulture));
        var ready = await ReadAsync(readyResponse, HttpStatusCode.OK);
        await SendProjectQuotationApiTests.SentAsync(setup, ready);
        Assert.NotEmpty(await SendProjectQuotationApiTests.LinksOfAsync(setup.Factory, original.Id));

        var copy = await CopyOfAsync(setup, original.Id);

        using var comments = await SendAsync(setup.Manager, HttpMethod.Get, $"{UrlOf(setup, copy.Id)}/comments");
        Assert.Equal(0, (await JsonOfAsync(comments, HttpStatusCode.OK)).GetArrayLength());
        using var tasks = await SendAsync(setup.Manager, HttpMethod.Get, $"{UrlOf(setup, copy.Id)}/tasks");
        Assert.Equal(0, (await JsonOfAsync(tasks, HttpStatusCode.OK)).GetProperty("tasks").GetArrayLength());
        Assert.Null(copy.EstimationTaskId);
        Assert.Empty(await SendProjectQuotationApiTests.LinksOfAsync(setup.Factory, copy.Id));
        Assert.Equal(["Created"], await HistoryOfAsync(setup.Factory, copy.Id));
    }
}
