using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Expiration;
using Modules.Quotations.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.SendProjectQuotationApiTests;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La página del cliente de una cotización de proyecto (spec 2026-12-15 de envío, CA-1, CA-2, CA-4 y CA-5): consultar y aprobar por el
/// enlace del correo, sin sesión, contra Postgres real. Cada prueba envía su cotización y saca el token del correo recordado, que es
/// lo único que tiene el cliente. Datos de seed del harness y textos inventados; el cuerpo público lleva la clave <c>token</c>, que el
/// script de subida de la evidencia redacta.
/// </summary>
public sealed class PublicProjectApprovalApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    internal const string ApprovedEvent = "quotations.project-quotation.approved.v1";

    internal static readonly string[] ForbiddenKeys =
    [
        "rates", "rate", "hourlyRate", "suggested", "suggestedTotal", "comments", "clientRequest", "estimatorMemberId", "estimatorName",
        "recordedBy", "recordedByName", "channel", "serviceTypeId", "serviceTypes", "allowedActions", "missing", "pricing"
    ];

    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    // Una cotización enviada, con su cliente de correo propio, y el token que le llegó (lo único que tiene el cliente).
    internal static async Task<Sent> SentToTheClientAsync(Setup setup, decimal developmentRate = 120_000m)
    {
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup, developmentRate);
        var sent = await SentAsync(setup, ready);
        var token = TokenOf(setup.Factory.Email.SentTo(address)[^1]);
        return new Sent(setup, sent, token, await SlugOfAsync(setup.Factory, setup.TenantId), address);
    }

    internal sealed record Sent(Setup Setup, ProjectQuotationDto Quotation, string Token, string Slug, string Address);

    private static readonly System.Net.IPAddress IngressNode = System.Net.IPAddress.Parse("10.50.0.21");

    private static int _nextIp;

    // Una IP de visitante distinta en cada llamada (198.18.0.0/15, reservada para pruebas): cada cliente público tiene su propia cubeta
    // en los limitadores aunque compartan host.
    internal static string NextIp()
    {
        var next = Interlocked.Increment(ref _nextIp);
        return $"198.18.{next / 250}.{(next % 250) + 1}";
    }

    // Como la página de la SPA: sin sesión, con X-Qep-Client y llegando desde el ingress de confianza con la IP del visitante.
    internal static HttpClient PublicClient(QepApiFactory factory, string? visitorIp = null)
    {
        var client = new HttpClient(factory.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IngressNode))
        {
            BaseAddress = factory.Server.BaseAddress,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Real-IP", visitorIp ?? NextIp());
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Qep-Client", "web");
        return client;
    }

    internal static string PublicUrl(string slug, string path) => $"/api/v1/public/projects/{slug}/quotation/{path}";

    internal static async Task<HttpResponseMessage> PublicPostAsync(
        HttpClient client, string slug, string path, object body, string? evidence = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, PublicUrl(slug, path)) { Content = JsonContent.Create(body) };
        var response = await client.SendAsync(request, Ct);
        if (evidence is not null)
        {
            await ApiEvidence.WriteAsync(evidence, request, body, response);
        }

        return response;
    }

    internal static Task<HttpResponseMessage> LookupAsync(HttpClient client, string slug, string? token, string? evidence = null) =>
        PublicPostAsync(client, slug, "lookup", new { token }, evidence);

    internal static Task<HttpResponseMessage> PublicApproveAsync(
        HttpClient client, string slug, string? token, IReadOnlyList<Guid>? phases = null, string? evidence = null) =>
        PublicPostAsync(client, slug, "approve", new { token, acceptedOptionalPhaseIds = phases ?? [] }, evidence);

    // La vista previa pública: el mismo cuerpo que aprobar, sin escribir nada.
    internal static Task<HttpResponseMessage> PublicPreviewAsync(
        HttpClient client, string slug, string? token, IReadOnlyList<Guid>? phases = null, string? evidence = null) =>
        PublicPostAsync(client, slug, "preview", new { token, acceptedOptionalPhaseIds = phases ?? [] }, evidence);

    // Un problema sin lo que cambia entre dos 404 iguales: el rastreo y la ruta (que lleva el slug).
    internal static string WithoutTrace(JsonElement problem) =>
        JsonSerializer.Serialize(
            problem.EnumerateObject()
                .Where(property => property.Name is not ("traceId" or "instance"))
                .ToDictionary(property => property.Name, property => property.Value));

    internal static async Task<IReadOnlyList<JsonElement>> AuditEntriesOfAsync(QepApiFactory factory, Guid quotationId, string action) =>
        [.. (await EventsOfAsync(factory, AuditEvent, quotationId)).Where(entry => entry.GetProperty("action").GetString() == action)];

    private static async Task<ProjectQuotationDto> ConsoleAsync(Setup setup, Guid quotationId)
    {
        using var response = await SendAsync(setup.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{quotationId}");
        return await ReadAsync(response, HttpStatusCode.OK);
    }

    // CA-5: la página trae lo que lee el cliente y nada de lo interno.
    [Fact]
    public async Task TheLookupCarriesOnlyTheClientView()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        const string comment = "Comentario interno que el cliente no debe ver 7f3a";
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup, developmentRate: 987_654m);
        using var commented = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{ready.Id}/comments", new { text = comment, fileIds = Array.Empty<Guid>() });
        Assert.Equal(HttpStatusCode.Created, commented.StatusCode);
        var sent = await SentAsync(setup, ready);
        var token = TokenOf(Assert.Single(setup.Factory.Email.SentTo(address)));
        var slug = await SlugOfAsync(setup.Factory, setup.TenantId);
        using var client = PublicClient(setup.Factory);

        using var response = await LookupAsync(client, slug, token, "projects_public_quotation_lookup.json");

        var page = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(("Open", "Quotations Test Org"), (page.GetProperty("state").GetString(), page.GetProperty("tenantName").GetString()));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("logoUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, page.GetProperty("approval").ValueKind);
        var view = page.GetProperty("quotation");
        Assert.Equal(sent.QuotationNumber, view.GetProperty("quotationNumber").GetString());
        Assert.Equal(sent.Version, view.GetProperty("version").GetInt64());
        Assert.Equal(
            ["Descubrimiento", "Construcción", "Pruebas", "Salida a producción", "App móvil"],
            view.GetProperty("phases").EnumerateArray().Select(phase => phase.GetProperty("name").GetString()));
        var milestones = view.GetProperty("milestones").EnumerateArray().ToList();
        Assert.Equal(["Al aprobar", "Al entregar construcción", "Al cierre"], milestones.Select(milestone => milestone.GetProperty("name").GetString()));
        Assert.Equal([27_200_000m, 20_400_000m, 20_400_000m], milestones.Select(milestone => milestone.GetProperty("base").GetDecimal()));
        Assert.Equal([532_000m, 399_000m, 399_000m], milestones.Select(milestone => milestone.GetProperty("taxAmount").GetDecimal()));

        var names = PropertyNamesDeep(page).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(ForbiddenKeys, key => Assert.DoesNotContain(key, names));
        var text = page.GetRawText();
        Assert.DoesNotContain(comment, text, StringComparison.Ordinal);
        Assert.DoesNotContain("pacientes agenden", text, StringComparison.Ordinal);
        Assert.DoesNotContain("987654", text, StringComparison.Ordinal);
        Assert.DoesNotContain(setup.EstimatorId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(setup.LeadId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(token, text, StringComparison.Ordinal);
    }

    // CA-1 y CA-5: el cliente aprueba por el enlace, con y sin la fase opcional; queda aprobada como de enlace, sin persona detrás.
    [Fact]
    public async Task TheClientApprovesWithAndWithoutTheOptionalPhase()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var first = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);

        using var response = await PublicApproveAsync(client, first.Slug, first.Token, evidence: "projects_public_quotation_approved.json");

        var page = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("Approved", page.GetProperty("state").GetString());
        var approval = page.GetProperty("approval");
        Assert.Equal(InDays(0), approval.GetProperty("approvedOn").GetString());
        Assert.Empty(approval.GetProperty("acceptedOptionalPhaseIds").EnumerateArray());
        var names = PropertyNamesDeep(page).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("channel", names);
        Assert.DoesNotContain("recordedBy", names);
        var console = await ConsoleAsync(setup, first.Quotation.Id);
        Assert.Equal(("Approved", "Link", (Guid?)null), (console.Status, console.Approval!.Channel, console.Approval.RecordedBy));
        Assert.Null(console.Approval.RecordedByName);
        Assert.Equal(first.Quotation.Version + 1, console.Version);
        Assert.Equal([532_000m, 399_000m, 399_000m], console.Pricing!.Milestones.Select(milestone => milestone.TaxAmount));
        Assert.Equal(
            ["Created", "ScopeSubmitted", "MarkedReady", "Sent", "Approved"], await HistoryOfAsync(setup.Factory, first.Quotation.Id));
        var details = await HistoryDetailsOfAsync(setup.Factory, first.Quotation.Id);
        Assert.Equal("Aprobada por el cliente (enlace).", details[^1]);
        var audit = Assert.Single(await AuditEntriesOfAsync(setup.Factory, first.Quotation.Id, "quotation.project.approved"));
        Assert.Equal("System", audit.GetProperty("actorType").GetString());
        Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, first.Quotation.Id));

        // Con la fase opcional: cuatro hitos y el total de la tarjeta.
        var second = await SentToTheClientAsync(setup);
        using var withOptional = await PublicApproveAsync(
            client, second.Slug, second.Token, [setup.Prototype.Mobile], "projects_public_quotation_approved_with_optional_phase.json");

        var optionalPage = await JsonOfAsync(withOptional, HttpStatusCode.OK);
        Assert.Equal(
            [setup.Prototype.Mobile.ToString()],
            optionalPage.GetProperty("approval").GetProperty("acceptedOptionalPhaseIds").EnumerateArray().Select(id => id.GetString()));
        var approved = await ConsoleAsync(setup, second.Quotation.Id);
        var milestones = approved.Pricing!.Milestones;
        Assert.Equal(4, milestones.Count);
        var phase = milestones[3];
        Assert.Equal(("App móvil", 9_500_000m, 0m), (phase.Name, phase.Base, phase.TaxAmount));
        Assert.Equal(78_830_000m, approved.Pricing.Totals.Total);
    }

    // Tarjeta 529, CA-8: la página no tiene sesión, así que el formato regional del tenant viaja con ella (consultar y aprobar); sin la
    // moneda por defecto, porque la del documento ya va en quotation.currency.
    [Fact]
    public async Task TheLookupCarriesTheTenantRegionalFormat()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        await SetTenantRegionalFormatAsync(
            setup.Factory,
            setup.TenantId,
            Modules.Tenancy.Domain.TenantDateFormats.MonthDayYear,
            Modules.Tenancy.Domain.TenantNumberFormats.DotDecimal);
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);

        using var lookup = await LookupAsync(
            client, sent.Slug, sent.Token, "projects_public_quotation_lookup_regional_format.json");

        var regional = (await JsonOfAsync(lookup, HttpStatusCode.OK)).GetProperty("regional");
        Assert.Equal(
            ("America/Bogota", "MM/dd/yyyy", "1,234.56"),
            (regional.GetProperty("timeZone").GetString(), regional.GetProperty("dateFormat").GetString(), regional.GetProperty("numberFormat").GetString()));
        Assert.Equal(
            ["timeZone", "dateFormat", "numberFormat"], regional.EnumerateObject().Select(property => property.Name));
        using var approve = await PublicApproveAsync(client, sent.Slug, sent.Token);
        var approvedRegional = (await JsonOfAsync(approve, HttpStatusCode.OK)).GetProperty("regional");
        Assert.Equal(regional.GetRawText(), approvedRegional.GetRawText());
    }

    // CA-8: una empresa sin fila de configuración regional (el tenant simulado del stub) no inventa un formato: regional es null y la
    // página cae a sus defaults. Con una empresa real la fila siempre existe, así que el directorio de empresas del host derivado
    // responde «sin configuración» y todo lo demás lo resuelve el real.
    [Fact]
    public async Task TheLookupCarriesNullRegionalWhenTheTenantHasNoSettings()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var withoutSettings = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var original = services.Single(descriptor => descriptor.ServiceType == typeof(Modules.Tenancy.Application.ITenantDirectory));
            services.Remove(original);
            services.Add(new ServiceDescriptor(
                typeof(Modules.Tenancy.Application.ITenantDirectory),
                provider => WithoutRegionalSettings.Wrap(
                    (Modules.Tenancy.Application.ITenantDirectory)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!)),
                original.Lifetime));
        }));
        using var client = new HttpClient(withoutSettings.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IngressNode))
        {
            BaseAddress = withoutSettings.Server.BaseAddress,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Real-IP", NextIp());
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Qep-Client", "web");

        using var lookup = await LookupAsync(client, sent.Slug, sent.Token);

        var page = await JsonOfAsync(lookup, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, page.GetProperty("regional").ValueKind);
        Assert.Equal("Open", page.GetProperty("state").GetString());
    }

    // El directorio de empresas real salvo la lectura del formato regional, que responde «sin fila».
    // DispatchProxy genera una subclase en tiempo de ejecución: no puede sellarse.
#pragma warning disable CA1852
    private class WithoutRegionalSettings : System.Reflection.DispatchProxy
    {
        private Modules.Tenancy.Application.ITenantDirectory inner = null!;

        internal static Modules.Tenancy.Application.ITenantDirectory Wrap(Modules.Tenancy.Application.ITenantDirectory directory)
        {
            var proxy = Create<Modules.Tenancy.Application.ITenantDirectory, WithoutRegionalSettings>();
            ((WithoutRegionalSettings)(object)proxy).inner = directory;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(Modules.Tenancy.Application.ITenantDirectory.GetRegionalSettingsAsync))
            {
                return Task.FromResult<Modules.Tenancy.Application.TenantRegionalSettings?>(null);
            }

            try
            {
                return targetMethod.Invoke(inner, args);
            }
            catch (System.Reflection.TargetInvocationException exception) when (exception.InnerException is not null)
            {
                throw exception.InnerException;
            }
        }
    }

#pragma warning restore CA1852

    // CA-4: aprobar dos veces devuelve la aprobada, sin cambiar nada y aunque el cuerpo traiga otras fases.
    [Fact]
    public async Task ApprovingTwiceReturnsTheApproved()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        using var first = await PublicApproveAsync(client, sent.Slug, sent.Token);
        var firstPage = await JsonOfAsync(first, HttpStatusCode.OK);

        using var again = await PublicApproveAsync(
            client, sent.Slug, sent.Token, [setup.Prototype.Mobile], "projects_public_quotation_approve_twice.json");

        var secondPage = await JsonOfAsync(again, HttpStatusCode.OK);
        Assert.Equal("Approved", secondPage.GetProperty("state").GetString());
        Assert.Equal(firstPage.GetProperty("approval").GetRawText(), secondPage.GetProperty("approval").GetRawText());
        Assert.Empty(secondPage.GetProperty("approval").GetProperty("acceptedOptionalPhaseIds").EnumerateArray());
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent", "Approved"], await HistoryOfAsync(setup.Factory, sent.Quotation.Id));
        Assert.Single(await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, "quotation.project.approved"));
        Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, sent.Quotation.Id));
        using var lookup = await LookupAsync(client, sent.Slug, sent.Token);
        Assert.Equal("Approved", (await JsonOfAsync(lookup, HttpStatusCode.OK)).GetProperty("state").GetString());
    }

    // CA-4: dos aprobaciones por el mismo enlace a la vez dejan una, y las dos respuestas son la misma aprobada.
    [Fact]
    public async Task TwoPublicApprovalsAtOnceLeaveOne()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var one = PublicClient(setup.Factory);
        using var two = PublicClient(setup.Factory);

        var both = await Task.WhenAll(
            PublicApproveAsync(one, sent.Slug, sent.Token), PublicApproveAsync(two, sent.Slug, sent.Token));

        try
        {
            foreach (var response in both)
            {
                Assert.True(
                    response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
            }

            var pages = await Task.WhenAll(both.Select(response => JsonOfAsync(response, HttpStatusCode.OK)));
            Assert.Equal(pages[0].GetProperty("approval").GetRawText(), pages[1].GetProperty("approval").GetRawText());
        }
        finally
        {
            foreach (var response in both)
            {
                response.Dispose();
            }
        }

        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent", "Approved"], await HistoryOfAsync(setup.Factory, sent.Quotation.Id));
        Assert.Single(await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, "quotation.project.approved"));
        Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, sent.Quotation.Id));
        Assert.Equal(sent.Quotation.Version + 1, (await StoredAsync(setup.Factory, sent.Quotation.Id)).Version);
    }

    // CA-4: una aprobación pública contra una manual deja una sola; la que pierde ve su 412 (consola) o su 409 (página).
    [Fact]
    public async Task APublicApprovalAgainstAManualOneLeavesOne()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var client = PublicClient(setup.Factory);

        // La manual primero: el enlace se cierra, sin decir por qué.
        var closed = await SentToTheClientAsync(setup);
        var manualBody = new { approvedOn = InDays(0), channel = "Phone", acceptedOptionalPhaseIds = Array.Empty<Guid>() };
        using var manual = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{closed.Quotation.Id}/approve", manualBody,
            ifMatch: closed.Quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
        using var afterManual = await PublicApproveAsync(
            client, closed.Slug, closed.Token, evidence: "projects_public_quotation_closed_by_manual.json");
        await ProblemAsync(afterManual, HttpStatusCode.Conflict, "quotation.approval.closed");
        using var lookupAfterManual = await LookupAsync(client, closed.Slug, closed.Token);
        await ProblemAsync(lookupAfterManual, HttpStatusCode.Conflict, "quotation.approval.closed");
        Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, closed.Quotation.Id));

        // La carrera: las dos a la vez; una sola gana, y sólo queda una aprobación, un evento y un historial.
        var racing = await SentToTheClientAsync(setup);
        var both = await Task.WhenAll(
            SendAsync(
                setup.Manager, HttpMethod.Post, $"{QuotationsOf(setup.TenantId)}/{racing.Quotation.Id}/approve", manualBody,
                ifMatch: racing.Quotation.Version.ToString(CultureInfo.InvariantCulture)),
            PublicApproveAsync(client, racing.Slug, racing.Token));
        try
        {
            Assert.Single(both, response => response.StatusCode == HttpStatusCode.OK);
            var loser = both.Single(response => response.StatusCode != HttpStatusCode.OK);
            Assert.Contains(loser.StatusCode, new[] { HttpStatusCode.PreconditionFailed, HttpStatusCode.Conflict });
        }
        finally
        {
            foreach (var response in both)
            {
                response.Dispose();
            }
        }

        Assert.Single(await EventsOfAsync(setup.Factory, ApprovedEvent, racing.Quotation.Id));
        Assert.Single(await AuditEntriesOfAsync(setup.Factory, racing.Quotation.Id, "quotation.project.approved"));
        Assert.Single(await HistoryOfAsync(setup.Factory, racing.Quotation.Id), entry => entry == "Approved");
        Assert.Equal(racing.Quotation.Version + 1, (await StoredAsync(setup.Factory, racing.Quotation.Id)).Version);
    }

    // CA-1: editar, anular o vencer cierra la página aunque el cliente ya la tenga abierta: la consulta y la aprobación son 409.
    [Fact]
    public async Task EditingVoidingOrExpiringClosesTheOpenPage()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var client = PublicClient(setup.Factory);

        var edited = await SentToTheClientAsync(setup);
        using var open = await LookupAsync(client, edited.Slug, edited.Token);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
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
        using var lookupAfterEdit = await LookupAsync(client, edited.Slug, edited.Token, "projects_public_quotation_closed.json");
        await ProblemAsync(lookupAfterEdit, HttpStatusCode.Conflict, "quotation.approval.closed");
        using var approveAfterEdit = await PublicApproveAsync(client, edited.Slug, edited.Token);
        await ProblemAsync(approveAfterEdit, HttpStatusCode.Conflict, "quotation.approval.closed");
        var stored = await StoredAsync(setup.Factory, edited.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, edited.Quotation.Version + 1), (stored.Status, stored.Version));
        Assert.Null(stored.ProjectApproval);
        Assert.Empty(await EventsOfAsync(setup.Factory, ApprovedEvent, edited.Quotation.Id));

        var voided = await SentToTheClientAsync(setup);
        using var voidResponse = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{voided.Quotation.Id}/void",
            ifMatch: voided.Quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, voidResponse.StatusCode);
        using var lookupAfterVoid = await LookupAsync(client, voided.Slug, voided.Token);
        await ProblemAsync(lookupAfterVoid, HttpStatusCode.Conflict, "quotation.approval.closed");
        using var approveAfterVoid = await PublicApproveAsync(client, voided.Slug, voided.Token);
        await ProblemAsync(approveAfterVoid, HttpStatusCode.Conflict, "quotation.approval.closed");

        var expired = await SentToTheClientAsync(setup);
        await ExecuteSqlAsync(
            setup.Factory, $"UPDATE quotations.quotations SET valid_until = '2020-01-01' WHERE id = '{expired.Quotation.Id}'");
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IQuotationExpirationProcessor>().ExpirePastDueQuotationsAsync(Ct);
        }

        Assert.Equal(QuotationStatus.Expired, (await StoredAsync(setup.Factory, expired.Quotation.Id)).Status);
        using var lookupAfterExpiry = await LookupAsync(client, expired.Slug, expired.Token);
        await ProblemAsync(lookupAfterExpiry, HttpStatusCode.Conflict, "quotation.approval.closed");
        using var approveAfterExpiry = await PublicApproveAsync(client, expired.Slug, expired.Token);
        await ProblemAsync(approveAfterExpiry, HttpStatusCode.Conflict, "quotation.approval.closed");
    }

    // La vigencia vencida cierra la página aunque el barrido todavía no haya marcado la cotización como vencida; el día en que vence
    // todavía vale, y una ya aprobada se sigue mostrando.
    [Fact]
    public async Task AnExpiredValidityClosesThePageBeforeTheSweep()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        using var client = PublicClient(setup.Factory);

        var expired = await SentToTheClientAsync(setup);
        await SetValidUntilAsync(setup, expired.Quotation.Id, InDays(-1));
        using var lookup = await LookupAsync(client, expired.Slug, expired.Token);
        await ProblemAsync(lookup, HttpStatusCode.Conflict, "quotation.approval.closed");
        using var approve = await PublicApproveAsync(client, expired.Slug, expired.Token);
        await ProblemAsync(approve, HttpStatusCode.Conflict, "quotation.approval.closed");
        var stored = await StoredAsync(setup.Factory, expired.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, expired.Quotation.Version), (stored.Status, stored.Version));
        Assert.Null(stored.ProjectApproval);
        Assert.Empty(await EventsOfAsync(setup.Factory, ApprovedEvent, expired.Quotation.Id));

        var lastDay = await SentToTheClientAsync(setup);
        await SetValidUntilAsync(setup, lastDay.Quotation.Id, InDays(0));
        using var lookupOnTheLastDay = await LookupAsync(client, lastDay.Slug, lastDay.Token);
        Assert.Equal(HttpStatusCode.OK, lookupOnTheLastDay.StatusCode);
        using var approveOnTheLastDay = await PublicApproveAsync(client, lastDay.Slug, lastDay.Token);
        Assert.Equal(HttpStatusCode.OK, approveOnTheLastDay.StatusCode);

        await SetValidUntilAsync(setup, lastDay.Quotation.Id, InDays(-1));
        using var approvedAgain = await PublicApproveAsync(client, lastDay.Slug, lastDay.Token);
        Assert.Equal("Approved", (await JsonOfAsync(approvedAgain, HttpStatusCode.OK)).GetProperty("state").GetString());
        using var lookupApproved = await LookupAsync(client, lastDay.Slug, lastDay.Token);
        Assert.Equal("Approved", (await JsonOfAsync(lookupApproved, HttpStatusCode.OK)).GetProperty("state").GetString());
    }

    internal static async Task SetValidUntilAsync(Setup setup, Guid quotationId, string validUntil) =>
        Assert.Equal(
            1,
            await ExecuteSqlAsync(
                setup.Factory, $"UPDATE quotations.quotations SET valid_until = '{validUntil}' WHERE id = '{quotationId}'"));

    // CA-2: un token mal formado, inexistente, de otra empresa, o de una empresa inactiva o sin el módulo, es el mismo 404.
    [Fact]
    public async Task EveryUnknownTokenIsTheSame404()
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
            (own.Slug, ProjectApprovalTokens.NewToken()),
            (own.Slug, null),
            (own.Slug, other.Token),
            (other.Slug, own.Token),
            ("no-existe-esta-empresa", own.Token),
            (suspended.Slug, suspended.Token),
            (withoutModule.Slug, withoutModule.Token),
        };
        using var client = PublicClient(factory);

        string? expected = null;
        foreach (var (slug, token) in cases)
        {
            foreach (var route in new[] { "lookup", "approve" })
            {
                using var response = route == "lookup"
                    ? await LookupAsync(client, slug, token, token == own.Token[..42] ? "projects_public_quotation_not_found.json" : null)
                    : await PublicApproveAsync(client, slug, token);

                var problem = await ProblemAsync(response, HttpStatusCode.NotFound, "quotation.approval.not_found");
                Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
                expected ??= WithoutTrace(problem);
                Assert.Equal(expected, WithoutTrace(problem));
            }
        }

        // Ninguno cambió nada: la del dueño sigue abierta.
        using var stillOpen = await LookupAsync(client, own.Slug, own.Token);
        Assert.Equal(HttpStatusCode.OK, stillOpen.StatusCode);
    }

    // Las fases aceptadas son opcionales de esta cotización; una que no lo es, una ajena o una lista mal armada es 422 en su campo.
    [Fact]
    public async Task AnUnknownOrRequiredPhaseIs422()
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
            using var request = new HttpRequestMessage(HttpMethod.Post, PublicUrl(sent.Slug, "approve")) { Content = JsonContent.Create(body) };
            using var response = await client.SendAsync(request, Ct);
            if (name == "a required phase")
            {
                await ApiEvidence.WriteAsync("projects_public_quotation_phase_invalid.json", request, body, response);
            }

            var problem = await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "validation.failed");
            Assert.Equal(["acceptedOptionalPhaseIds"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        }

        var stored = await StoredAsync(setup.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version), (stored.Status, stored.Version));
        using var stillOpen = await LookupAsync(client, sent.Slug, sent.Token);
        Assert.Equal(HttpStatusCode.OK, stillOpen.StatusCode);
    }

    // Los limitadores por IP del visitante: 30 consultas y 10 aprobaciones por minuto; otra IP sigue con su cupo entero.
    [Fact]
    public async Task TheLimiterAnswers429PerIp()
    {
        var factory = await sharedHost.StartTestAsync();
        using var visitor = PublicClient(factory);
        using var other = PublicClient(factory);
        var token = ProjectApprovalTokens.NewToken();

        for (var attempt = 0; attempt < 30; attempt++)
        {
            using var allowed = await LookupAsync(visitor, "no-existe-esta-empresa", token);
            Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        }

        using var limited = await LookupAsync(visitor, "no-existe-esta-empresa", token);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.Equal("no-store", limited.Headers.CacheControl?.ToString());
        using var otherIp = await LookupAsync(other, "no-existe-esta-empresa", token);
        Assert.Equal(HttpStatusCode.NotFound, otherIp.StatusCode);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var allowed = await PublicApproveAsync(visitor, "no-existe-esta-empresa", token);
            Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        }

        using var approveLimited = await PublicApproveAsync(visitor, "no-existe-esta-empresa", token);
        Assert.Equal(HttpStatusCode.TooManyRequests, approveLimited.StatusCode);
        Assert.Equal("no-store", approveLimited.Headers.CacheControl?.ToString());
        using var otherApprove = await PublicApproveAsync(other, "no-existe-esta-empresa", token);
        Assert.Equal(HttpStatusCode.NotFound, otherApprove.StatusCode);
    }

    // La página no lee la sesión ni la cookie (el tenant sale del slug) y la defensa CSRF sigue puesta: con la autenticación real, sin
    // sesión y con X-Qep-Client responde igual con o sin una cookie ajena; sin X-Qep-Client es el 403 de CSRF (spec D-6).
    [Fact]
    public async Task ThePublicRoutesNeedNoSessionAndIgnoreTheCookieWithRealAuth()
    {
        // Host propio, fuera del pool: la prueba deriva el host (autenticación real) y la fábrica del pool guardaría ese host derivado
        // todo el ensamblado.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var realAuth = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:UseDevelopmentStub", "false");
            builder.UseSetting("Authentication:Audience", "qep-quotations-public-tests");
        });
        using var client = new HttpClient(realAuth.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IngressNode))
        {
            BaseAddress = realAuth.Server.BaseAddress,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Real-IP", NextIp());
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Qep-Client", "web");

        using var plain = await LookupAsync(client, sent.Slug, sent.Token);
        using var withCookie = new HttpRequestMessage(HttpMethod.Post, PublicUrl(sent.Slug, "lookup"))
        {
            Content = JsonContent.Create(new { token = sent.Token }),
        };
        withCookie.Headers.Add("Cookie", "qep_session=una-sesion-de-otra-empresa");
        using var cookie = await client.SendAsync(withCookie, Ct);
        using var withoutHeader = new HttpClient(realAuth.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IngressNode))
        {
            BaseAddress = realAuth.Server.BaseAddress,
        };
        using var noClientHeader = await withoutHeader.PostAsJsonAsync(
            PublicUrl(sent.Slug, "lookup"), new { token = sent.Token }, Ct);

        // La vista previa del total (tarjeta 529) corre igual: sin sesión y con X-Qep-Client es 200; sin él, el 403 de CSRF.
        using var preview = await PublicPreviewAsync(client, sent.Slug, sent.Token, [setup.Prototype.Mobile]);
        using var previewWithoutHeader = await withoutHeader.PostAsJsonAsync(
            PublicUrl(sent.Slug, "preview"), new { token = sent.Token, acceptedOptionalPhaseIds = Array.Empty<Guid>() }, Ct);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal("no-store", preview.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, previewWithoutHeader.StatusCode);
        Assert.Contains("X-Qep-Client", await previewWithoutHeader.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal(HttpStatusCode.OK, cookie.StatusCode);
        Assert.Equal(await plain.Content.ReadAsStringAsync(Ct), await cookie.Content.ReadAsStringAsync(Ct));
        Assert.Equal("no-store", cookie.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, noClientHeader.StatusCode);
        Assert.Contains("X-Qep-Client", await noClientHeader.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }
}
