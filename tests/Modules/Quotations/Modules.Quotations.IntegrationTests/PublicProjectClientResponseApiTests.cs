using System.Globalization;
using System.Net;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Expiration;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.PublicProjectApprovalApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.SendProjectQuotationApiTests;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El cliente pide cambios o rechaza desde el enlace (spec 792), contra Postgres real: las rutas, las carreras con su orden
/// provocado, los enlaces cerrados, el cupo y los logs. Las carreras decoran la unidad de trabajo y el repositorio reales del host
/// derivado; las demás peticiones van al host sin decorar, sobre la misma base.
/// </summary>
public sealed class PublicProjectClientResponseApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string RespondedEvent = "quotations.project-quotation.client-responded.v1";
    private const string ChangesAudit = "quotation.project.client_changes_requested";
    private const string RejectedAudit = "quotation.project.client_rejected";

    private static readonly System.Net.IPAddress IngressNode = System.Net.IPAddress.Parse("10.50.0.21");

    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static Task<HttpResponseMessage> ChangesAsync(HttpClient client, string slug, string? token, string? comment) =>
        PublicPostAsync(client, slug, "request-changes", new { token, comment });

    private static Task<HttpResponseMessage> RejectAsync(HttpClient client, string slug, string? token, string? reason = null) =>
        PublicPostAsync(client, slug, "reject", new { token, reason });

    private static async Task<JsonElement> PageAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task ExpectAsync(Task<HttpResponseMessage> request, HttpStatusCode status, string code)
    {
        using var response = await request;
        await ProblemAsync(response, status, code);
    }

    private static Task ExpectClosedAsync(Task<HttpResponseMessage> request) =>
        ExpectAsync(request, HttpStatusCode.Conflict, "quotation.approval.closed");

    private static (string? State, string? Answer, string? Comment) AnswerOf(JsonElement page)
    {
        var response = page.GetProperty("clientResponse");
        return (page.GetProperty("state").GetString(), response.GetProperty("answer").GetString(), response.GetProperty("comment").GetString());
    }

    // R1: queda enviada y abierta, vale la última respuesta y el historial conserva las dos completas.
    [Fact]
    public async Task AskingForChangesKeepsTheLinkOpenAndTheLastAnswerCounts()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        var longComment = new string('a', 2000);

        var first = await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, "Quitar la app móvil"));
        var second = await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, longComment));
        var lookup = await PageAsync(LookupAsync(client, sent.Slug, sent.Token));

        Assert.Equal(("Open", "ChangesRequested", "Quitar la app móvil"), AnswerOf(first));
        Assert.NotEqual(default, first.GetProperty("clientResponse").GetProperty("at").GetDateTimeOffset());
        Assert.Equal(("Open", "ChangesRequested", longComment), AnswerOf(second));
        Assert.Equal(("Open", "ChangesRequested", longComment), AnswerOf(lookup));
        var stored = await StoredAsync(setup.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version + 2), (stored.Status, stored.Version));
        Assert.Equal(
            [$"El cliente pidió cambios: Quitar la app móvil", $"El cliente pidió cambios: {longComment}"],
            (await HistoryDetailsOfAsync(setup.Factory, sent.Quotation.Id)).TakeLast(2));
        var events = await EventsOfAsync(setup.Factory, RespondedEvent, sent.Quotation.Id);
        Assert.Equal(2, events.Count);
        Assert.All(events, message => Assert.Equal("ChangesRequested", message.GetProperty("answer").GetString()));
        var audits = await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, ChangesAudit);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, audit => Assert.Equal("System", audit.GetProperty("actorType").GetString()));
        Assert.All(
            events.Concat(audits), message => Assert.DoesNotContain("app m", message.GetRawText(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepeatingTheSameCommentLeavesOne()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, "Quitar la app móvil"));

        var again = await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, "  Quitar la app móvil\n "));

        Assert.Equal(("Open", "ChangesRequested", "Quitar la app móvil"), AnswerOf(again));
        Assert.Equal(sent.Quotation.Version + 1, (await StoredAsync(setup.Factory, sent.Quotation.Id)).Version);
        Assert.Single(await HistoryOfAsync(setup.Factory, sent.Quotation.Id), entry => entry == "ClientChangesRequested");
        Assert.Single(await EventsOfAsync(setup.Factory, RespondedEvent, sent.Quotation.Id));
        Assert.Single(await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, ChangesAudit));
    }

    // R2: rechazar cierra el enlace sin crear un estado; por él se sigue viendo la respuesta, en sólo lectura.
    [Fact]
    public async Task RejectingClosesTheLinkAndStillShowsTheAnswer()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);

        var rejected = await PageAsync(RejectAsync(client, sent.Slug, sent.Token, "Muy costosa"));
        var lookup = await PageAsync(LookupAsync(client, sent.Slug, sent.Token));
        var again = await PageAsync(RejectAsync(client, sent.Slug, sent.Token, "Otro motivo"));

        foreach (var page in new[] { rejected, lookup, again })
        {
            Assert.Equal(("Rejected", "Rejected", "Muy costosa"), AnswerOf(page));
            Assert.Equal(JsonValueKind.Null, page.GetProperty("approval").ValueKind);
        }

        await ExpectClosedAsync(PublicApproveAsync(client, sent.Slug, sent.Token));
        await ExpectClosedAsync(PublicPreviewAsync(client, sent.Slug, sent.Token));
        await ExpectClosedAsync(ChangesAsync(client, sent.Slug, sent.Token, "Ya no"));
        var stored = await StoredAsync(setup.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version + 1), (stored.Status, stored.Version));
        Assert.Equal(
            "El cliente rechazó la cotización: Muy costosa", (await HistoryDetailsOfAsync(setup.Factory, sent.Quotation.Id))[^1]);
        Assert.Single(await EventsOfAsync(setup.Factory, RespondedEvent, sent.Quotation.Id));
        Assert.Single(await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, RejectedAudit));

        var withoutReason = await SentToTheClientAsync(setup);
        var page2 = await PageAsync(RejectAsync(client, withoutReason.Slug, withoutReason.Token, "   "));
        Assert.Equal(("Rejected", "Rejected", (string?)null), AnswerOf(page2));
    }
}
