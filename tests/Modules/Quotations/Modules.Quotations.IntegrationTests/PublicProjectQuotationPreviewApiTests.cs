using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.PublicProjectApprovalApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.SendProjectQuotationApiTests;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La vista previa pública del total (tarjeta 529): lo que el cliente ve al marcar fases opcionales en la página del correo, sin sesión
/// y sin escribir. Cada prueba envía su cotización y saca el token del correo recordado, que es lo único que tiene el cliente. Datos de
/// seed del harness; el cuerpo lleva la clave <c>token</c>, que el script de subida de la evidencia redacta.
/// </summary>
public sealed class PublicProjectQuotationPreviewApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static (decimal Base, decimal Tax, decimal Total, decimal TotalWithOptional) TotalsOf(JsonElement totals) =>
        (totals.GetProperty("base").GetDecimal(),
            totals.GetProperty("tax").GetDecimal(),
            totals.GetProperty("total").GetDecimal(),
            totals.GetProperty("totalWithOptional").GetDecimal());

    // Una cotización en «lista» con las duraciones del prototipo (10, 30, 15, 5 y 20 en la opcional) guardadas en el alcance y la
    // vista del cliente mostrándolas o no (spec 798).
    internal static async Task<ProjectQuotationDto> ReadyWithDurationsAsync(Setup setup, bool showSchedule)
    {
        var created = await InPricingAsync(setup, submit: false);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        var scopeBody = JsonSerializer.SerializeToNode(setup.Prototype.ScopeBody(), JsonSerializerOptions.Web)!;
        int[] days = [10, 30, 15, 5, 20];
        for (var index = 0; index < days.Length; index++)
        {
            scopeBody["phases"]![index]!["durationBusinessDays"] = days[index];
        }

        using var scope = await SendAsync(setup.Manager, HttpMethod.Put, $"{url}/scope", scopeBody, ifMatch: "1");
        var saved = await ReadAsync(scope, HttpStatusCode.OK);
        using var submit = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/submit-scope", ifMatch: saved.Version.ToString(CultureInfo.InvariantCulture));
        var submitted = await ReadAsync(submit, HttpStatusCode.OK);
        var company = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var priced = await SavePricingAsync(
            setup,
            submitted,
            setup.Prototype.PricingBody(setup.Prototype.FortyThirtyThirty(), AccountOf(company), InDays(30)));
        using var ready = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/ready", ifMatch: priced.Version.ToString(CultureInfo.InvariantCulture));
        var quotation = await ReadAsync(ready, HttpStatusCode.OK);
        if (!showSchedule)
        {
            return quotation;
        }

        using var view = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{url}/client-view",
            new { showPhasePrices = true, showHours = false, showSchedule = true },
            ifMatch: quotation.Version.ToString(CultureInfo.InvariantCulture));
        var version = (await JsonOfAsync(view, HttpStatusCode.OK)).GetProperty("version").GetInt64();
        return quotation with { Version = version };
    }

    private static async Task<Sent> SentWithScheduleAsync(Setup setup)
    {
        var address = (await SetClientEmailAsync(setup))!;
        var sent = await SentAsync(setup, await ReadyWithDurationsAsync(setup, showSchedule: true));
        return new Sent(setup, sent, TokenOf(setup.Factory.Email.SentTo(address)[^1]), await SlugOfAsync(setup.Factory, setup.TenantId), address);
    }

    // CA-1, CA-2, CA-3 y CA-6: el total con la fase opcional es el de la tarjeta, no escribe nada y es el mismo que queda al aprobar.
    [Fact]
    public async Task ThePublicPreviewIsWhatTheLinkApprovalFreezes()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentWithScheduleAsync(setup);
        using var client = PublicClient(setup.Factory);

        using var response = await PublicPreviewAsync(
            client, sent.Slug, sent.Token, [setup.Prototype.Mobile], "projects_public_quotation_preview.json");

        var preview = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(["totals"], preview.EnumerateObject().Select(property => property.Name));
        var totals = preview.GetProperty("totals");
        Assert.Equal((77_500_000m, 1_330_000m, 78_830_000m), (TotalsOf(totals).Base, TotalsOf(totals).Tax, TotalsOf(totals).Total));
        // Spec 798: 10 + 30 + 15 + 5 de las obligatorias y 20 de la opcional marcada.
        Assert.Equal(80, totals.GetProperty("totalBusinessDays").GetInt32());
        var names = PropertyNamesDeep(preview).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(ForbiddenKeys, key => Assert.DoesNotContain(key, names));
        Assert.DoesNotContain(sent.Token, preview.GetRawText(), StringComparison.Ordinal);

        // No escribió: la cotización sigue enviada, sin aprobación, sin historial, evento ni auditoría de aprobar, y la página sigue abierta.
        var stored = await StoredAsync(setup.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version), (stored.Status, stored.Version));
        Assert.Null(stored.ProjectApproval);
        Assert.DoesNotContain("Approved", await HistoryOfAsync(setup.Factory, sent.Quotation.Id));
        Assert.Empty(await EventsOfAsync(setup.Factory, ApprovedEvent, sent.Quotation.Id));
        Assert.Empty(await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, "quotation.project.approved"));
        using var lookup = await LookupAsync(client, sent.Slug, sent.Token);
        Assert.Equal("Open", (await JsonOfAsync(lookup, HttpStatusCode.OK)).GetProperty("state").GetString());

        // Y es el que queda al aprobar por el enlace con la misma selección.
        using var approve = await PublicApproveAsync(client, sent.Slug, sent.Token, [setup.Prototype.Mobile]);
        var approved = await JsonOfAsync(approve, HttpStatusCode.OK);
        Assert.Equal(totals.GetRawText(), approved.GetProperty("quotation").GetProperty("totals").GetRawText());
    }

    // Tarjeta 753: la opcional marcada deja un total que no cabe. La vista previa pública y aprobar por el enlace dan el mismo 422.
    [Fact]
    public async Task PublicOptionalPhasesThatDoNotFitAreRejectedInThePreviewAndTheApproval()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ProjectApprovalPreviewApiTests.ReadyWithAnOptionalThatDoesNotFitAsync(setup);
        var sent = await SentAsync(setup, ready);
        var token = TokenOf(setup.Factory.Email.SentTo(address)[^1]);
        var slug = await SlugOfAsync(setup.Factory, setup.TenantId);
        using var client = PublicClient(setup.Factory);

        using var previewWith = await PublicPreviewAsync(client, slug, token, [setup.Prototype.Mobile]);
        using var approveWith = await PublicApproveAsync(client, slug, token, [setup.Prototype.Mobile]);

        await ProblemAsync(previewWith, HttpStatusCode.UnprocessableEntity, "quotation.quotation.total_too_large");
        await ProblemAsync(approveWith, HttpStatusCode.UnprocessableEntity, "quotation.quotation.total_too_large");
        var stored = await StoredAsync(setup.Factory, sent.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Version), (stored.Status, stored.Version));
        Assert.Null(stored.ProjectApproval);

        using var previewWithout = await PublicPreviewAsync(client, slug, token);
        using var approveWithout = await PublicApproveAsync(client, slug, token);

        Assert.Equal(HttpStatusCode.OK, previewWithout.StatusCode);
        Assert.Equal(HttpStatusCode.OK, approveWithout.StatusCode);
        Assert.Equal(600_000_000_000m, (await StoredAsync(setup.Factory, sent.Id)).Total);
    }

    // CA-1: sin fases opcionales es el total del documento, y totalWithOptional es el mismo que muestra la página.
    [Fact]
    public async Task WithoutOptionalPhasesThePublicPreviewIsTheDocumentTotal()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);

        using var response = await PublicPreviewAsync(client, sent.Slug, sent.Token);

        var totals = (await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("totals");
        Assert.Equal((68_000_000m, 1_330_000m, 69_330_000m), (TotalsOf(totals).Base, TotalsOf(totals).Tax, TotalsOf(totals).Total));
        using var lookup = await LookupAsync(client, sent.Slug, sent.Token);
        var page = (await JsonOfAsync(lookup, HttpStatusCode.OK)).GetProperty("quotation").GetProperty("totals");
        Assert.Equal(page.GetProperty("totalWithOptional").GetDecimal(), totals.GetProperty("totalWithOptional").GetDecimal());
    }

    // CA-4: un token mal formado, inexistente, de otra empresa, o de una empresa inactiva o sin el módulo, es el mismo 404 que consultar.
    [Fact]
    public async Task AnUnknownTokenPreviewIsTheSame404AsTheLookup()
    {
        var factory = await sharedHost.StartTestAsync();
        var own = await SentToTheClientAsync(await ProjectPricingSupport.SetUpAsync(factory));
        var other = await SentToTheClientAsync(await ProjectPricingSupport.SetUpAsync(factory));
        var suspended = await SentToTheClientAsync(await ProjectPricingSupport.SetUpAsync(factory));
        var withoutModule = await SentToTheClientAsync(await ProjectPricingSupport.SetUpAsync(factory));
        using var _ = own.Setup.Manager;
        using var __ = other.Setup.Manager;
        using var ___ = suspended.Setup.Manager;
        using var ____ = withoutModule.Setup.Manager;
        Assert.Equal(1, await ExecuteSqlAsync(factory, $"UPDATE tenancy.tenants SET status = 'Suspended' WHERE id = '{suspended.Setup.TenantId}'"));
        await DisableModuleAsync(factory, withoutModule.Setup.TenantId, Modules.Tenancy.Domain.TenantModuleKeys.Projects);
        var cases = new (string Slug, string? Token)[]
        {
            (own.Slug, own.Token[..42]),
            (own.Slug, PublicLinkTokens.NewToken()),
            (own.Slug, null),
            (own.Slug, other.Token),
            (other.Slug, own.Token),
            ("no-existe-esta-empresa", own.Token),
            (suspended.Slug, suspended.Token),
            (withoutModule.Slug, withoutModule.Token),
        };
        using var client = PublicClient(factory);

        foreach (var (slug, token) in cases)
        {
            using var lookup = await LookupAsync(client, slug, token);
            var expected = WithoutTrace(await ProblemAsync(lookup, HttpStatusCode.NotFound, "quotation.approval.not_found"));
            using var preview = await PublicPreviewAsync(client, slug, token, [own.Setup.Prototype.Mobile]);

            var problem = await ProblemAsync(preview, HttpStatusCode.NotFound, "quotation.approval.not_found");
            Assert.Equal("no-store", preview.Headers.CacheControl?.ToString());
            Assert.Equal(expected, WithoutTrace(problem));
        }

        // Ninguno cambió nada: la del dueño sigue abierta.
        using var stillOpen = await LookupAsync(client, own.Slug, own.Token);
        Assert.Equal(HttpStatusCode.OK, stillOpen.StatusCode);
    }

    // CA-4: el enlace cerrado (editada, aprobada por el enlace) y la vigencia vencida son 409; el día en que vence todavía vale.
    [Fact]
    public async Task APreviewOfAClosedLinkIs409()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var client = PublicClient(setup.Factory);

        var edited = await SentToTheClientAsync(setup);
        using var edit = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            $"{QuotationsOf(setup.TenantId)}/{edited.Quotation.Id}",
            new
            {
                name = "Otro nombre",
                clientRequest = "Otro pedido",
                leadMemberId = setup.LeadId,
                estimatorMemberId = setup.EstimatorId,
                promisedOn = "2027-03-01",
            },
            ifMatch: edited.Quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        using var afterEdit = await PublicPreviewAsync(client, edited.Slug, edited.Token);
        await ProblemAsync(afterEdit, HttpStatusCode.Conflict, "quotation.approval.closed");
        Assert.Equal("no-store", afterEdit.Headers.CacheControl?.ToString());

        var approved = await SentToTheClientAsync(setup);
        using var approve = await PublicApproveAsync(client, approved.Slug, approved.Token);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        using var afterApprove = await PublicPreviewAsync(client, approved.Slug, approved.Token, [setup.Prototype.Mobile]);
        await ProblemAsync(afterApprove, HttpStatusCode.Conflict, "quotation.approval.closed");

        var expired = await SentToTheClientAsync(setup);
        await SetValidUntilAsync(setup, expired.Quotation.Id, InDays(-1));
        using var afterExpiry = await PublicPreviewAsync(
            client, expired.Slug, expired.Token, evidence: "projects_public_quotation_preview_closed.json");
        await ProblemAsync(afterExpiry, HttpStatusCode.Conflict, "quotation.approval.closed");
        Assert.Equal("no-store", afterExpiry.Headers.CacheControl?.ToString());
        var stored = await StoredAsync(setup.Factory, expired.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, expired.Quotation.Version), (stored.Status, stored.Version));

        var lastDay = await SentToTheClientAsync(setup);
        await SetValidUntilAsync(setup, lastDay.Quotation.Id, InDays(0));
        using var onTheLastDay = await PublicPreviewAsync(client, lastDay.Slug, lastDay.Token);
        Assert.Equal(HttpStatusCode.OK, onTheLastDay.StatusCode);
    }

    // CA-4: reenviar, anular y aprobar a mano también cierran el enlace de la vista previa, como el de aprobar.
    [Fact]
    public async Task APreviewOfAResentVoidedOrManuallyApprovedLinkIs409()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var client = PublicClient(setup.Factory);

        var resent = await SentToTheClientAsync(setup);
        using var resend = await PostSendAsync(setup, resent.Quotation);
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        using var afterResend = await PublicPreviewAsync(client, resent.Slug, resent.Token, [setup.Prototype.Mobile]);
        await ProblemAsync(afterResend, HttpStatusCode.Conflict, "quotation.approval.closed");

        var voided = await SentToTheClientAsync(setup);
        using var voidResponse = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{voided.Quotation.Id}/void",
            ifMatch: voided.Quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, voidResponse.StatusCode);
        using var afterVoid = await PublicPreviewAsync(client, voided.Slug, voided.Token, [setup.Prototype.Mobile]);
        await ProblemAsync(afterVoid, HttpStatusCode.Conflict, "quotation.approval.closed");

        var manual = await SentToTheClientAsync(setup);
        using var approval = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{manual.Quotation.Id}/approve",
            new { approvedOn = InDays(0), channel = "Phone", acceptedOptionalPhaseIds = Array.Empty<Guid>() },
            ifMatch: manual.Quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        using var afterManual = await PublicPreviewAsync(client, manual.Slug, manual.Token, [setup.Prototype.Mobile]);
        await ProblemAsync(afterManual, HttpStatusCode.Conflict, "quotation.approval.closed");
        Assert.Equal("no-store", afterManual.Headers.CacheControl?.ToString());
    }

    // CA-4: una fase obligatoria, ajena, un id vacío o repetido, o la lista que falta, son 422 en su único campo.
    [Fact]
    public async Task AnInvalidPhaseListInThePreviewIs422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        var bodies = new Dictionary<string, object>
        {
            ["a required phase"] = new { token = sent.Token, acceptedOptionalPhaseIds = new[] { setup.Prototype.Build } },
            ["a phase of another quotation"] = new { token = sent.Token, acceptedOptionalPhaseIds = new[] { Guid.CreateVersion7() } },
            ["an empty id"] = new { token = sent.Token, acceptedOptionalPhaseIds = new[] { Guid.Empty } },
            ["a repeated phase"] = new { token = sent.Token, acceptedOptionalPhaseIds = new[] { setup.Prototype.Mobile, setup.Prototype.Mobile } },
            ["a missing list"] = new { token = sent.Token },
        };

        foreach (var (name, body) in bodies)
        {
            using var response = await PublicPostAsync(
                client, sent.Slug, "preview", body, name == "a required phase" ? "projects_public_quotation_preview_phase_invalid.json" : null);

            var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            Assert.Equal(["acceptedOptionalPhaseIds"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        }

        var stored = await StoredAsync(setup.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version), (stored.Status, stored.Version));
    }

    // CA-4: el estado va antes que el campo: con la vigencia vencida y una lista mala responde 409, no 422.
    [Fact]
    public async Task AnExpiredPreviewWithABadListIs409NotA422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        await SetValidUntilAsync(setup, sent.Quotation.Id, InDays(-1));
        using var client = PublicClient(setup.Factory);

        using var response = await PublicPreviewAsync(client, sent.Slug, sent.Token, [Guid.Empty]);

        await ProblemAsync(response, HttpStatusCode.Conflict, "quotation.approval.closed");
    }

    // CA-5: el limitador por IP del visitante es propio (60 por minuto) y no comparte la cubeta de consultar; otra IP sigue con su cupo.
    [Fact]
    public async Task ThePreviewLimiterAnswers429PerIp()
    {
        var factory = await sharedHost.StartTestAsync();
        using var visitor = PublicClient(factory);
        using var other = PublicClient(factory);
        var token = PublicLinkTokens.NewToken();

        for (var attempt = 0; attempt < 60; attempt++)
        {
            using var allowed = await PublicPreviewAsync(visitor, "no-existe-esta-empresa", token);
            Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
            Assert.Equal("no-store", allowed.Headers.CacheControl?.ToString());
        }

        using var limited = await PublicPreviewAsync(visitor, "no-existe-esta-empresa", token);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.Equal("no-store", limited.Headers.CacheControl?.ToString());
        using var otherIp = await PublicPreviewAsync(other, "no-existe-esta-empresa", token);
        Assert.Equal(HttpStatusCode.NotFound, otherIp.StatusCode);

        // La cubeta de consultar no se gastó con las casillas: el visitante todavía puede recargar la página.
        using var lookup = await LookupAsync(visitor, "no-existe-esta-empresa", token);
        Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
    }
}
