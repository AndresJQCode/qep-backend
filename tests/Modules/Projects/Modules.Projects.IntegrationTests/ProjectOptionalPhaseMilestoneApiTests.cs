using System.Net;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Domain.Catalog;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Quotations.Domain;
using Modules.Storage.Application;
using Npgsql;
using Qep.Testing;
using ProjectBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-23 (tarjeta 670), paso 6: la fase opcional agregada suma un hito al plan de pagos. Los esperados son literales: cuatro
/// hitos congelados (4.000.000, 5.000.000, 1.000.000 y 2.000.000) e «Integraciones» con un solo ítem de 1.234.567 al 19 %.</summary>
public sealed class ProjectOptionalPhaseMilestoneApiTests
{
    private const decimal IntegrationsValue = 1_234_567m;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Opened(
        QepApiFactory Factory, InMemoryObjectStorage Storage, Setup Setup, Guid ProjectId, HttpClient Biller, HttpClient Lina,
        IAsyncDisposable Database)
        : IAsyncDisposable
    {
        public string Board => $"{ProjectsUrl()}/{ProjectId}";

        public string AddUrl => $"{Board}/optional-phases/{IntegrationsPhase}";

        public async ValueTask DisposeAsync()
        {
            Biller.Dispose();
            Lina.Dispose();
            Setup.Dispose();
            Factory.Dispose();
            await Database.DisposeAsync();
        }
    }

    // Una cotización Fixed en pesos que cobra IVA, con «Integraciones» sin aceptar al aprobar y su tipo de servicio al 19 %.
    private static async Task<Opened> OpenProjectAsync()
    {
        var storage = new InMemoryObjectStorage();
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.RemoveAll<IObjectStorage>();
            services.AddSingleton<IObjectStorage>(storage);
        });
        var members = await SeedMembersAsync(factory);
        var lead = CreateLeadClient(factory, members);
        var customerId = await CreateCustomerAsync(lead);
        var quotation = await CreateQuotationWithPlanAsync(factory, lead, members, customerId);
        var plan = SeedPlan(members.Worker.MembershipId);
        var phases = plan.Scope.Phases
            .Select(phase => phase.Id == IntegrationsPhase
                ? phase with { Items = [.. phase.Items.Select(item => item with { Value = IntegrationsValue })] }
                : phase)
            .ToList();
        await SetPlanAsync(factory, quotation.Id, plan with { Scope = plan.Scope with { Phases = phases } });
        var taxed = new ProjectServiceTypeSnapshot(
            MobileServiceType, "Implantación", Guid.CreateVersion7(), Guid.CreateVersion7(), 19, ProductKind.Service, SalesUnit.Service);
        await ApproveWithBillingAsync(
            factory, quotation.Id, ProjectBillingMode.Fixed, currency: "COP", serviceTypes: [taxed]);
        var setup = new Setup(members, lead, customerId, quotation);
        var projectId = await CreateProjectAsync(factory, setup);
        return new Opened(
            factory, storage, setup, projectId, CreateBiller(factory, setup), CreateManagerMemberClient(factory, members.Lead), database);
    }

    private static async Task<JsonElement> AddAsync(Opened opened, object? body = null)
    {
        using var response = await SendAsync(
            opened.Lina, HttpMethod.Post, opened.AddUrl, body, "projects_optional_phase_milestone_added.json", "\"1\"");
        return await OpenedBoard.JsonOfAsync(response, HttpStatusCode.Created);
    }

    private static async Task<List<JsonElement>> MilestonesAsync(Opened opened) =>
        [.. (await GetBillingAsync(opened.Biller, opened.ProjectId)).GetProperty("milestones").EnumerateArray()];

    private static decimal?[] Percents(IEnumerable<JsonElement> milestones) =>
        [.. milestones.Select(milestone => milestone.GetProperty("percent").ValueKind == JsonValueKind.Null
            ? (decimal?)null
            : milestone.GetProperty("percent").GetDecimal())];

    private static decimal[] Decimals(IEnumerable<JsonElement> milestones, string property) =>
        [.. milestones.Select(milestone => milestone.GetProperty(property).GetDecimal())];

    private static async Task<string> QuotationSnapshotAsync(Opened opened)
    {
        await using var connection = new NpgsqlConnection(opened.Factory.Services.GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase"));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT version::text || status || total::text || project_approval::text || project_plan_pricing::text " +
            "FROM quotations.quotations WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", opened.Setup.Quotation.Id);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task AnOldClientWithoutABodyAddsABillableMilestone()
    {
        await using var opened = await OpenProjectAsync();
        var before = await MilestonesAsync(opened);

        await AddAsync(opened);

        var billing = await GetBillingAsync(opened.Biller, opened.ProjectId);
        var milestones = billing.GetProperty("milestones").EnumerateArray().ToList();
        Assert.Equal(before.Select(milestone => milestone.GetRawText()), milestones.Take(4).Select(milestone => milestone.GetRawText()));
        var added = milestones[4];
        Assert.Equal("Integraciones", added.GetProperty("name").GetString());
        Assert.Equal("PhaseDelivery", added.GetProperty("trigger").GetString());
        Assert.Equal(IntegrationsPhase, added.GetProperty("phaseId").GetGuid());
        Assert.NotEqual(IntegrationsPhase, added.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, added.GetProperty("date").ValueKind);
        Assert.Equal(JsonValueKind.Null, added.GetProperty("percent").ValueKind);
        Assert.Equal(1_234_567m, added.GetProperty("base").GetDecimal());
        Assert.Equal(1_234_567m, added.GetProperty("taxableBase").GetDecimal());
        Assert.Equal(234_567.73m, added.GetProperty("taxAmount").GetDecimal());
        Assert.Equal(13_734_567m, billing.GetProperty("totals").GetProperty("agreed").GetDecimal());
        Assert.Equal(0, billing.GetProperty("charges").GetArrayLength());

        using var board = await SendAsync(opened.Lina, HttpMethod.Get, opened.Board);
        using var list = await SendAsync(opened.Lina, HttpMethod.Get, ProjectsUrl());
        Assert.DoesNotContain("1234567", await BodyAsync(board), StringComparison.Ordinal);
        Assert.DoesNotContain("1234567", await BodyAsync(list), StringComparison.Ordinal);

        var milestoneId = added.GetProperty("id").GetGuid();
        var charge = await ChargeAsync(opened.Biller, opened.ProjectId, milestoneId);
        Assert.Equal(1_234_567m, charge.GetProperty("base").GetDecimal());
        Assert.Equal(234_567.73m, charge.GetProperty("taxAmount").GetDecimal());
        using var again = await SendAsync(
            opened.Biller, HttpMethod.Post, $"{opened.Board}/milestones/{milestoneId}/charge");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task RecalculatingShowsPercentsThatAddUpTo100()
    {
        await using var opened = await OpenProjectAsync();
        var before = await MilestonesAsync(opened);
        var quotationBefore = await QuotationSnapshotAsync(opened);

        await AddAsync(opened, new { paymentPlan = "RecalculatePercentages" });

        var milestones = await MilestonesAsync(opened);
        Assert.Equal([30.22m, 37.78m, 7.56m, 15.11m, 9.33m], Percents(milestones));
        foreach (var property in new[] { "base", "taxableBase", "exemptBase", "taxAmount", "total" })
        {
            Assert.Equal(Decimals(before, property), Decimals(milestones.Take(4), property));
        }

        Assert.Equal(quotationBefore, await QuotationSnapshotAsync(opened));
    }

    [Fact]
    public async Task AnInvalidPaymentPlanIs422AndAnEmptyJsonBodyIsNot()
    {
        await using var opened = await OpenProjectAsync();

        using var invalid = await SendAsync(
            opened.Lina, HttpMethod.Post, opened.AddUrl, new { paymentPlan = "Half" },
            "projects_optional_phase_invalid_payment_plan.json", "\"1\"");
        using var empty = new HttpRequestMessage(HttpMethod.Post, opened.AddUrl)
        {
            Content = new StringContent(string.Empty, Encoding.UTF8, "application/json"),
        };
        empty.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var accepted = await opened.Lina.SendAsync(empty, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var (code, errors) = await ProblemOfAsync(invalid);
        Assert.Equal("validation.failed", code);
        Assert.True(errors.ContainsKey("paymentPlan"), "errors.paymentPlan is missing");
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
    }

    [Fact]
    public async Task AnExecutedProjectGetsNoMilestone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Executed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        using var lina = CreateManagerMemberClient(factory, setup.Members.Lead);
        var before = (await GetBillingAsync(biller, projectId)).GetProperty("milestones").GetRawText();

        using var response = await SendAsync(
            lina, HttpMethod.Post, $"{ProjectsUrl()}/{projectId}/optional-phases/{IntegrationsPhase}", ifMatch: "\"1\"");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(before, (await GetBillingAsync(biller, projectId)).GetProperty("milestones").GetRawText());
    }

    [Fact]
    public async Task TwoAdditionsAtOnceLeaveOneMilestone()
    {
        await using var opened = await OpenProjectAsync();

        var responses = await Task.WhenAll(
            SendAsync(opened.Lina, HttpMethod.Post, opened.AddUrl, ifMatch: "\"1\""),
            SendAsync(opened.Lina, HttpMethod.Post, opened.AddUrl, ifMatch: "\"1\""));
        using var one = responses[0];
        using var two = responses[1];

        await AssertRaceStatusesAsync(opened.Factory, [HttpStatusCode.Created, HttpStatusCode.PreconditionFailed], responses);
        Assert.Equal(5, (await MilestonesAsync(opened)).Count);
    }

    // La versión del proyecto tapa este índice en la prueba anterior: aquí se fuerza.
    [Fact]
    public async Task ASecondRowOfTheSamePhaseIsAConcurrencyConflict()
    {
        await using var opened = await OpenProjectAsync();
        ProjectAddedMilestone Row() => ProjectAddedMilestone.Create(
            Guid.Parse(TenantId), opened.ProjectId, IntegrationsPhase, "Integraciones", OptionalPhasePaymentPlan.FixedAmount,
            new ProjectChargeAmounts(10m, 10m, 0m, 1.9m), DateTimeOffset.UtcNow);
        async Task SaveAsync(ProjectAddedMilestone milestone)
        {
            await using var scope = opened.Factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IProjectAddedMilestoneRepository>().Add(milestone);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(Ct);
        }

        await SaveAsync(Row());

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => SaveAsync(Row()));
    }

    [Fact]
    public async Task APurchaseOrderCoversTheAddedMilestone()
    {
        await using var opened = await OpenProjectAsync();
        await AddAsync(opened);
        var milestoneId = (await MilestonesAsync(opened))[4].GetProperty("id").GetGuid();

        using var order = await SendAsync(
            opened.Biller, HttpMethod.Post, $"{opened.Board}/purchase-orders",
            new
            {
                number = "OC-2026-311",
                issuedOn = "2026-12-01",
                amount = 2_000_000m,
                milestoneIds = new[] { milestoneId },
                chargeIds = Array.Empty<Guid>(),
                note = (string?)null,
                fileId = await UploadAsync(opened),
            });
        var body = await OpenedBoard.JsonOfAsync(order, HttpStatusCode.Created);
        var charge = await ChargeAsync(opened.Biller, opened.ProjectId, milestoneId);

        Assert.Equal([milestoneId], body.GetProperty("milestoneIds").EnumerateArray().Select(value => value.GetGuid()));
        Assert.Equal("OC-2026-311", charge.GetProperty("purchaseOrder").GetProperty("number").GetString());
    }

    private static async Task<Guid> UploadAsync(Opened opened)
    {
        byte[] pdf = "%PDF-1.4 prueba"u8.ToArray();
        using var response = await SendAsync(
            opened.Biller, HttpMethod.Post, $"{opened.Board}/purchase-orders/files",
            new { name = "oc.pdf", mimeType = "application/pdf", sizeBytes = pdf.Length });
        var fileId = (await OpenedBoard.JsonOfAsync(response, HttpStatusCode.Created)).GetProperty("fileId").GetGuid();
        await using var connection = new NpgsqlConnection(opened.Factory.Services.GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase"));
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT storage_key FROM storage.file_resources WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", fileId);
        await opened.Storage.UploadAsync((string)(await command.ExecuteScalarAsync(Ct))!, pdf, "application/pdf", Ct);
        return fileId;
    }
}
