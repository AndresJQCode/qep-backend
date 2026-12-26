using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.PublicProjectApprovalApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.SendProjectQuotationApiTests;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Saber si el cliente abrió la cotización (spec 796, R1 y R4), por HTTP contra Postgres real: las aperturas en el detalle y la
/// lista, la precisión de un minuto, el reenvío, la vista previa que no cuenta, la carrera con aprobar y el aislamiento de tenant.
/// </summary>
public sealed class ProjectQuotationViewsApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    [Fact]
    public async Task OpeningTheLinkShowsInTheDetailAndTheList()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        var before = await DetailAsync(setup, sent.Quotation.Id);
        Assert.Equal((null, null), (before.FirstViewedAt, before.LastViewedAt));

        await LookAsync(client, sent);

        var detail = await DetailAsync(setup, sent.Quotation.Id);
        Assert.NotNull(detail.FirstViewedAt);
        Assert.Equal(detail.FirstViewedAt, detail.LastViewedAt);
        var row = await RowAsync(setup, sent.Quotation.Id);
        Assert.Equal(detail.FirstViewedAt, row.GetProperty("firstViewedAt").GetDateTimeOffset());
        Assert.Equal(detail.LastViewedAt, row.GetProperty("lastViewedAt").GetDateTimeOffset());
        Assert.Equal((before.Version, before.UpdatedAt), (detail.Version, detail.UpdatedAt));

        // La versión de antes de la apertura sigue sirviendo para editar: abrir la página no le da un 412 al líder.
        using var edit = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{sent.Quotation.Id}",
            new
            {
                name = "Otro nombre",
                clientRequest = "Otro pedido",
                leadMemberId = setup.LeadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn = "2027-03-01",
            },
            ifMatch: before.Version.ToString(CultureInfo.InvariantCulture));
        await JsonOfAsync(edit, HttpStatusCode.OK);
    }

    [Fact]
    public async Task ASecondViewMovesOnlyTheLastOne()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        await LookAsync(client, sent);
        var first = (await OpenLinkAsync(setup, sent.Quotation.Id)).FirstViewedAt;
        Assert.Equal(
            1,
            await ExecuteSqlAsync(
                setup.Factory,
                "UPDATE quotations.project_approval_links SET last_viewed_at = last_viewed_at - interval '2 minutes' "
                + $"WHERE quotation_id = '{sent.Quotation.Id}' AND revoked_at IS NULL"));

        await LookAsync(client, sent);

        var moved = await OpenLinkAsync(setup, sent.Quotation.Id);
        Assert.Equal(first, moved.FirstViewedAt);
        Assert.True(moved.LastViewedAt > first);

        await LookAsync(client, sent);

        var again = await OpenLinkAsync(setup, sent.Quotation.Id);
        Assert.Equal((moved.FirstViewedAt, moved.LastViewedAt), (again.FirstViewedAt, again.LastViewedAt));
    }

    [Fact]
    public async Task ResendingStartsWithoutViews()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        await LookAsync(client, sent);

        using var resend = await PostSendAsync(setup, sent.Quotation);
        var resent = await ReadAsync(resend, HttpStatusCode.OK);

        Assert.Equal((null, null), (resent.FirstViewedAt, resent.LastViewedAt));
        var viewed = (await LinksOfAsync(setup.Factory, sent.Quotation.Id))[0];
        using var old = await LookupAsync(client, sent.Slug, sent.Token);
        await ProblemAsync(old, HttpStatusCode.Conflict, "quotation.approval.closed");
        var links = await LinksOfAsync(setup.Factory, sent.Quotation.Id);
        Assert.Equal((viewed.FirstViewedAt, viewed.LastViewedAt), (links[0].FirstViewedAt, links[0].LastViewedAt));
        Assert.Equal((null, null), (links[^1].FirstViewedAt, links[^1].LastViewedAt));
    }

    // R4: ni la vista previa de la consola ni la del cliente al marcar fases cuentan como abierta.
    [Fact]
    public async Task TheConsolePreviewIsNotAView()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);

        using var consoleView = await SendAsync(
            setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{sent.Quotation.Id}/client-view");
        await JsonOfAsync(consoleView, HttpStatusCode.OK);
        using var preview = await PublicPreviewAsync(client, sent.Slug, sent.Token);
        await JsonOfAsync(preview, HttpStatusCode.OK);

        var detail = await DetailAsync(setup, sent.Quotation.Id);
        Assert.Equal((null, null), (detail.FirstViewedAt, detail.LastViewedAt));
    }

    [Fact]
    public async Task ViewingWhileApprovingLosesNothing()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        using var other = PublicClient(setup.Factory);

        var responses = await Task.WhenAll(
            LookupAsync(client, sent.Slug, sent.Token), PublicApproveAsync(other, sent.Slug, sent.Token));

        foreach (var response in responses)
        {
            using (response)
            {
                await JsonOfAsync(response, HttpStatusCode.OK);
            }
        }

        Assert.Equal(QuotationStatus.Approved, (await StoredAsync(setup.Factory, sent.Quotation.Id)).Status);
        Assert.NotNull(Assert.Single(await LinksOfAsync(setup.Factory, sent.Quotation.Id)).ApprovedAt);
    }

    [Fact]
    public async Task TheViewOfAnotherTenantIsNotTouched()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        var link = await OpenLinkAsync(setup, sent.Quotation.Id);

        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProjectApprovalLinkRepository>()
                .RecordViewAsync(Guid.CreateVersion7(), link.Id, DateTimeOffset.UtcNow, Token);
        }

        var after = await OpenLinkAsync(setup, sent.Quotation.Id);
        Assert.Equal((null, null), (after.FirstViewedAt, after.LastViewedAt));
    }

    private static async Task LookAsync(HttpClient client, Sent sent)
    {
        using var response = await LookupAsync(client, sent.Slug, sent.Token);
        await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task<ProjectQuotationDto> DetailAsync(Setup setup, Guid quotationId)
    {
        using var response = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotationId}");
        return await ReadAsync(response, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> RowAsync(Setup setup, Guid quotationId)
    {
        using var response = await SendAsync(setup.Manager, HttpMethod.Get, QuotationsOf(setup.TenantId));
        var page = await JsonOfAsync(response, HttpStatusCode.OK);
        return Assert.Single(page.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == quotationId);
    }

    private static async Task<ProjectApprovalLink> OpenLinkAsync(Setup setup, Guid quotationId) =>
        Assert.Single(await LinksOfAsync(setup.Factory, quotationId), link => link.RevokedAt is null);
}
