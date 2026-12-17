using System.Net;
using System.Text.Json;
using Modules.Quotations.Domain;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.PublicProjectApprovalApiTests;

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

    // CA-1, CA-2, CA-3 y CA-6: el total con la fase opcional es el de la tarjeta, no escribe nada y es el mismo que queda al aprobar.
    [Fact]
    public async Task ThePublicPreviewIsWhatTheLinkApprovalFreezes()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);

        using var response = await PublicPreviewAsync(
            client, sent.Slug, sent.Token, [setup.Prototype.Mobile], "projects_public_quotation_preview.json");

        var preview = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(["totals"], preview.EnumerateObject().Select(property => property.Name));
        var totals = preview.GetProperty("totals");
        Assert.Equal((77_500_000m, 1_330_000m, 78_830_000m), (TotalsOf(totals).Base, TotalsOf(totals).Tax, TotalsOf(totals).Total));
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
}
