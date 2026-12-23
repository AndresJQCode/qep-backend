using System.Net;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using Qep.Testing;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>La descarga del PDF de la prefactura por HTTP contra Postgres (tarjeta 660). Todo es real menos el transporte hacia
/// <c>qcode-pdf</c>: se afirma sobre los <c>data</c> que viajan al servicio.</summary>
public sealed class ProjectPreInvoicePdfApiTests
{
    private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D];

    private static Task<(Testcontainers.PostgreSql.PostgreSqlContainer Database, QepApiFactory Factory)> OpenWithPdfAsync(
        QCodePdfStubHandler handler, Action<IServiceCollection>? more = null) =>
        OpenAsync(configureServices: services =>
        {
            services.AddHttpClient(QCodePdfClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
            more?.Invoke(services);
        });

    private static string ChargeUrl(Guid projectId, Guid chargeId) => $"{ProjectsUrl()}/{projectId}/charges/{chargeId}";

    private static string PreInvoiceUrl(Guid projectId, Guid chargeId) => $"{ChargeUrl(projectId, chargeId)}/pre-invoice";

    private static string PdfUrl(Guid projectId, Guid chargeId) => $"{PreInvoiceUrl(projectId, chargeId)}/pdf";

    private static string IfMatch(long version) => $"\"{version}\"";

    private static Guid IdOf(JsonElement charge) => charge.GetProperty("id").GetGuid();

    private static long VersionOf(JsonElement charge) => charge.GetProperty("version").GetInt64();

    private static async Task DownloadAsync(HttpClient client, Guid projectId, Guid chargeId, string fileName)
    {
        using var response = await SendAsync(client, HttpMethod.Get, PdfUrl(projectId, chargeId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(fileName, response.Content.Headers.ContentDisposition?.FileName);
        Assert.Equal(Pdf, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    private static JsonElement DataOf(QCodePdfStubHandler handler) => handler.Requests[^1].Json().GetProperty("data");

    private static string? Text(JsonElement data, string name) => data.GetProperty(name).GetString();

    private static async Task<string?> CodeOfDownloadAsync(HttpClient client, Guid projectId, Guid chargeId, HttpStatusCode expected)
    {
        using var response = await SendAsync(client, HttpMethod.Get, PdfUrl(projectId, chargeId));
        Assert.Equal(expected, response.StatusCode);
        return (await ProblemOfAsync(response)).Code;
    }

    [Fact]
    public async Task TheMilestonePreInvoiceIsDownloaded()
    {
        var handler = QCodePdfStubHandler.Returning(Pdf);
        var (database, factory) = await OpenWithPdfAsync(handler);
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await ProjectPreInvoicesApiTests.EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        await DownloadAsync(biller, projectId, IdOf(charge), "Prefactura-1.pdf");

        var data = DataOf(handler);
        Assert.Equal("1", Text(data, "number"));
        Assert.Equal("Generada", Text(data, "statusLabel"));
        Assert.Equal("Verde Esencial S.A.S.", Text(data, "customerName"));
        Assert.StartsWith("NIT 900.", Text(data, "customerIdentification"), StringComparison.Ordinal);
        Assert.Equal("QCode S.A.S.", Text(data, "companyName"));
        Assert.StartsWith("NIT ", Text(data, "companyIdentification"), StringComparison.Ordinal);
        var account = data.GetProperty("account");
        Assert.Equal("Bancolombia", Text(account, "bankName"));
        Assert.Equal("100-USD", Text(account, "accountNumber"));
        var listed = (await GetBillingAsync(biller, projectId)).GetProperty("charges").EnumerateArray().Single();
        Assert.Equal(4_570_000m, listed.GetProperty("total").GetDecimal());
        Assert.Equal("US$ 4.570.000,00", Text(data.GetProperty("totals"), "total"));
    }

    [Fact]
    public async Task TheHoursPreInvoiceCarriesTheAdvance()
    {
        var handler = QCodePdfStubHandler.Returning(Pdf);
        var clock = new MutableTenantClock(new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero));
        var (database, factory) = await OpenWithPdfAsync(handler, clock.Replace());
        await using var _ = database;
        using var __ = factory;
        var quoted = await ProjectChargeDraftsApiTests.OpenQuotedAsync(factory);
        using var ___ = quoted.Setup;
        await ProjectChargeDraftsApiTests.SeedEntryAsync(factory, quoted.Project, quoted.Workshops, quoted.Lina, "2026-12-09", 360);
        foreach (var day in new[] { "2026-12-10", "2026-12-11", "2026-12-14" })
        {
            await ProjectChargeDraftsApiTests.SeedEntryAsync(factory, quoted.Project, quoted.Map, quoted.Lina, day, 1_320);
        }

        using var client = CreateBillingClient(factory);
        await ProjectAdvanceDiscountApiTests.PaidAdvanceAsync(client, quoted.Project);
        using var billing = await SendAsync(client, HttpMethod.Get, $"{ProjectsUrl()}/{quoted.Project}/billing");
        var version = (await OpenedBoard.JsonOfAsync(billing, HttpStatusCode.OK)).GetProperty("version").GetInt64();
        await ProjectPreInvoicesApiTests.EnableAsync(client, quoted.Project, version);
        var id = await ProjectChargeDraftsApiTests.DraftIdAsync(client, quoted.Project);
        using var confirmed = await SendAsync(
            client, HttpMethod.Post, $"{ChargeUrl(quoted.Project, id)}/confirm", ifMatch: IfMatch(1));
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

        await DownloadAsync(client, quoted.Project, id, "Prefactura-1.pdf");

        var data = DataOf(handler);
        Assert.Equal(4, data.GetProperty("lines").GetArrayLength());
        Assert.Equal("$ 3.819.533,33", Text(data.GetProperty("totals"), "total"));
    }

    [Fact]
    public async Task WithoutAnAccountItIsDownloadedWithoutTheBlock()
    {
        var handler = QCodePdfStubHandler.Returning(Pdf);
        var (database, factory) = await OpenWithPdfAsync(handler);
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        await ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.quotations SET billing_bank_name = NULL, billing_account_number = NULL WHERE id = '{setup.Quotation.Id}'");
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await ProjectPreInvoicesApiTests.EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        await DownloadAsync(biller, projectId, IdOf(charge), "Prefactura-1.pdf");

        Assert.Equal(JsonValueKind.Null, DataOf(handler).GetProperty("account").ValueKind);
    }

    [Fact]
    public async Task AVoidedOneSaysSoAndTheNextOneReplacesIt()
    {
        var handler = QCodePdfStubHandler.Returning(Pdf);
        var (database, factory) = await OpenWithPdfAsync(handler);
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await ProjectPreInvoicesApiTests.EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        using var responded = await SendAsync(
            biller, HttpMethod.Post, $"{PreInvoiceUrl(projectId, IdOf(charge))}/respond",
            new { answer = "ChangesRequested", comment = "Falta la orden de compra" }, ifMatch: IfMatch(VersionOf(charge)));
        var changes = await OpenedBoard.JsonOfAsync(responded, HttpStatusCode.OK);
        await DownloadAsync(biller, projectId, IdOf(charge), "Prefactura-1.pdf");
        Assert.Equal("CON CAMBIOS", Text(DataOf(handler), "watermark"));

        using var generated = await SendAsync(
            biller, HttpMethod.Post, PreInvoiceUrl(projectId, IdOf(charge)), ifMatch: IfMatch(VersionOf(changes)));
        var again = await OpenedBoard.JsonOfAsync(generated, HttpStatusCode.OK);
        await DownloadAsync(biller, projectId, IdOf(charge), "Prefactura-2.pdf");
        Assert.Equal("2", Text(DataOf(handler), "number"));
        Assert.Null(Text(DataOf(handler), "watermark"));

        using var voided = await VoidChargeAsync(biller, projectId, IdOf(charge), Reason, IfMatch(VersionOf(again)));
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        await DownloadAsync(biller, projectId, IdOf(charge), "Prefactura-2.pdf");
        Assert.Equal("ANULADA", Text(DataOf(handler), "watermark"));
    }

    [Fact]
    public async Task AChargeWithoutPreInvoiceIs404()
    {
        var handler = QCodePdfStubHandler.Returning(Pdf);
        var (database, factory) = await OpenWithPdfAsync(handler);
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);
        var other = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ApproveWithBillingAsync(factory, other.Id, ProjectBillingMode.Fixed);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, $"{ProjectsUrl()}/from-quotation",
            new { quotationId = other.Id, name = "Tienda en línea", responsibleMemberId = setup.Members.Worker.MembershipId });
        var otherId = (await OpenedBoard.JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var withoutPreInvoice = await CodeOfDownloadAsync(biller, projectId, IdOf(charge), HttpStatusCode.NotFound);
        var ofAnotherProject = await CodeOfDownloadAsync(biller, otherId, IdOf(charge), HttpStatusCode.NotFound);

        Assert.Equal("projects.pre_invoice.not_found", withoutPreInvoice);
        Assert.Equal("projects.charge.not_found", ofAnotherProject);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task WithoutThePermissionOrFromAnotherCompanyItIs403()
    {
        var handler = QCodePdfStubHandler.Returning(Pdf);
        var (database, factory) = await OpenWithPdfAsync(handler);
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);
        using var foreigner = CreateClient(factory, SubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var withoutPermission = await SendAsync(reader, HttpMethod.Get, PdfUrl(Guid.CreateVersion7(), Guid.CreateVersion7()));
        using var fromElsewhere = await SendAsync(foreigner, HttpMethod.Get, PdfUrl(Guid.CreateVersion7(), Guid.CreateVersion7()));

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, fromElsewhere.StatusCode);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task AQCodePdfRejectionIs502()
    {
        var handler = QCodePdfStubHandler.Responding(HttpStatusCode.BadRequest, """{"error":"Error compilando documento Typst"}""");
        var (database, factory) = await OpenWithPdfAsync(handler);
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        var projectId = await CreateProjectAsync(factory, setup);
        using var biller = CreateBiller(factory, setup);
        await ProjectPreInvoicesApiTests.EnableAsync(biller, projectId);
        var charge = await ChargeAsync(biller, projectId, AdvanceMilestone);

        using var response = await SendAsync(biller, HttpMethod.Get, PdfUrl(projectId, IdOf(charge)));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var text = await BodyAsync(response);
        Assert.DoesNotContain("Typst", text, StringComparison.Ordinal);
        Assert.Contains("projects.pre_invoice.pdf_render_failed", text, StringComparison.Ordinal);
    }
}
