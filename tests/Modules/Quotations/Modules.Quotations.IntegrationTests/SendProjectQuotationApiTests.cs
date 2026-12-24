using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Npgsql;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Enviar una cotización de proyecto por correo con su enlace de aprobación por HTTP (spec 2026-12-15 de envío, CA-1, CA-3 y CA-6),
/// contra Postgres real y el canal de correo doble: cada prueba lleva su cotización a «lista» en su propio tenant, con un cliente de
/// correo <c>cliente-&lt;guid&gt;@example.com</c>. Datos de seed del harness y textos inventados; ninguna evidencia guarda el correo.
/// </summary>
public sealed class SendProjectQuotationApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string SentEvent = "quotations.quotation.sent.v1";

    private static readonly Regex TokenInLink = new(@"/cotizacion/[^#?\s]+#token=([A-Za-z0-9_-]{43})(?![A-Za-z0-9_-])", RegexOptions.Compiled);

    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    // El cliente del tenant con un correo propio (o sin correo): lo escribe la prueba por SQL, como ClearCustomerPhoneAsync.
    internal static async Task<string?> SetClientEmailAsync(Setup setup, bool withEmail = true)
    {
        var email = withEmail ? $"cliente-{Guid.CreateVersion7():N}@example.com" : null;
        Assert.Equal(
            1,
            await ExecuteSqlAsync(
                setup.Factory,
                $"UPDATE customers.customers SET email = {(email is null ? "NULL" : $"'{email}'")} WHERE id = '{setup.ClientId}'"));
        return email;
    }

    internal static string SendUrl(Setup setup, ProjectQuotationDto quotation) =>
        $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/send";

    internal static Task<HttpResponseMessage> PostSendAsync(
        Setup setup, ProjectQuotationDto quotation, long? version = null, string? evidence = null, HttpClient? client = null) =>
        SendAsync(
            client ?? setup.Manager,
            HttpMethod.Post,
            SendUrl(setup, quotation),
            evidence: evidence,
            ifMatch: (version ?? quotation.Version).ToString(CultureInfo.InvariantCulture));

    internal static async Task<ProjectQuotationDto> SentAsync(Setup setup, ProjectQuotationDto quotation)
    {
        using var response = await PostSendAsync(setup, quotation);
        return await ReadAsync(response, HttpStatusCode.OK);
    }

    // El token que le llegó al cliente: sale del enlace del texto del correo, no de la API (CA-6).
    internal static string TokenOf(EmailMessage message)
    {
        var match = TokenInLink.Match(message.TextBody);
        Assert.True(match.Success, "The email carries the approval link.");
        return match.Groups[1].Value;
    }

    internal static async Task<string> SlugOfAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ITenantDirectory>()
                   .GetSlugAsync(new TenantId(tenantId), Ct)
               ?? throw new InvalidOperationException("The tenant has no slug.");
    }

    internal static string AppBaseUrlOf(QepApiFactory factory) =>
        factory.Services.GetRequiredService<IOptions<NotificationsOptions>>().Value.AppBaseUrl.TrimEnd('/');

    internal static async Task<IReadOnlyList<ProjectApprovalLink>> LinksOfAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.ProjectApprovalLinks
            .AsNoTracking()
            .Where(link => link.QuotationId == new QuotationId(quotationId))
            .OrderBy(link => link.CreatedAt)
            .ToListAsync(Ct);
    }

    private static byte[] Sha256Of(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    // CA-1: enviar deja la cotización enviada, un correo al cliente con el enlace, y el enlace emitido para esa versión.
    [Fact]
    public async Task SendingEmailsALinkThatOpensTheSentVersion()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup);

        using var response = await PostSendAsync(setup, ready, evidence: "projects_quotation_sent.json");

        var sent = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal($"\"{ready.Version + 1}\"", response.Headers.ETag?.Tag);
        Assert.Equal(("Sent", "Ready", ready.Version + 1), (sent.Status, sent.Stage, sent.Version));
        Assert.NotNull(sent.SentAt);
        Assert.Equal(
            ["Update", "Void", "Comment", "ExportPdf", "Approve", "Send"],
            sent.AllowedActions.Where(action => action is "Update" or "Void" or "Comment" or "ExportPdf" or "Approve" or "Send"));
        var message = Assert.Single(setup.Factory.Email.SentTo(address));
        var slug = await SlugOfAsync(setup.Factory, setup.TenantId);
        var token = TokenOf(message);
        Assert.Contains($"{AppBaseUrlOf(setup.Factory)}/cotizacion/{slug}#token={token}", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("?token=", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(token, message.Subject, StringComparison.Ordinal);
        var link = Assert.Single(await LinksOfAsync(setup.Factory, ready.Id));
        Assert.Equal(Sha256Of(token), link.TokenHash);
        Assert.Equal((ready.Version + 1, true), (link.QuotationVersion, link.RevokedAt is null && link.ApprovedAt is null));
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent"], await HistoryOfAsync(setup.Factory, ready.Id));
        Assert.Contains("quotation.project.sent", await AuditActionsOfAsync(setup.Factory, ready.Id));
        Assert.Single(await EventsOfAsync(setup.Factory, SentEvent, ready.Id));
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Sent, ready.Version + 1), (stored.Status, stored.Version));

        // El enlace abre exactamente la versión enviada.
        using var visitor = PublicProjectApprovalApiTests.PublicClient(setup.Factory);
        using var lookup = await PublicProjectApprovalApiTests.LookupAsync(visitor, slug, token);
        var page = await JsonOfAsync(lookup, HttpStatusCode.OK);
        Assert.Equal("Open", page.GetProperty("state").GetString());
        Assert.Equal(sent.Version, page.GetProperty("quotation").GetProperty("version").GetInt64());
    }

    // CA-1: reenviar cambia el enlace y cierra el anterior; el historial y la auditoría dicen «reenviada».
    [Fact]
    public async Task ResendingChangesTheLinkAndClosesTheOldOne()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup);
        var first = await SentAsync(setup, ready);

        using var response = await PostSendAsync(setup, first, evidence: "projects_quotation_resent.json");

        var resent = await ReadAsync(response, HttpStatusCode.OK);
        Assert.Equal(("Sent", first.Version + 1), (resent.Status, resent.Version));
        var messages = setup.Factory.Email.SentTo(address);
        Assert.Equal(2, messages.Count);
        var (oldToken, newToken) = (TokenOf(messages[0]), TokenOf(messages[1]));
        Assert.NotEqual(oldToken, newToken);
        var links = await LinksOfAsync(setup.Factory, ready.Id);
        Assert.Equal(2, links.Count);
        Assert.Equal(Sha256Of(oldToken), links[0].TokenHash);
        Assert.NotNull(links[0].RevokedAt);
        Assert.Equal(Sha256Of(newToken), links[1].TokenHash);
        Assert.Null(links[1].RevokedAt);
        Assert.Equal(resent.Version, links[1].QuotationVersion);
        using var visitor = PublicProjectApprovalApiTests.PublicClient(setup.Factory);
        var slug = await SlugOfAsync(setup.Factory, setup.TenantId);
        using var oldLink = await PublicProjectApprovalApiTests.LookupAsync(visitor, slug, oldToken);
        await ProblemAsync(oldLink, HttpStatusCode.Conflict, "quotation.approval.closed");
        using var newLink = await PublicProjectApprovalApiTests.LookupAsync(visitor, slug, newToken);
        Assert.Equal("Open", (await JsonOfAsync(newLink, HttpStatusCode.OK)).GetProperty("state").GetString());
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent", "Resent"], await HistoryOfAsync(setup.Factory, ready.Id));
        Assert.Equal(
            ["quotation.project.sent", "quotation.project.resent"],
            (await AuditActionsOfAsync(setup.Factory, ready.Id))
                .Where(action => action is "quotation.project.sent" or "quotation.project.resent"));
    }

    [Fact]
    public async Task WithoutACustomerEmailIs422()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        await SetClientEmailAsync(setup, withEmail: false);
        var ready = await ReadyAsync(setup);
        var attemptsBefore = setup.Factory.Email.Attempts.Count;

        using var response = await PostSendAsync(setup, ready, evidence: "projects_quotation_send_email_required.json");

        await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.project.customer_email_required");
        Assert.Equal(attemptsBefore, setup.Factory.Email.Attempts.Count);
        Assert.Empty(await LinksOfAsync(setup.Factory, ready.Id));
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Draft, ready.Version), (stored.Status, stored.Version));
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady"], await HistoryOfAsync(setup.Factory, ready.Id));

        // No tomó el lease ni dejó falla: con correo, el siguiente envío sale.
        var address = (await SetClientEmailAsync(setup))!;
        using var retried = await PostSendAsync(setup, ready);
        Assert.Equal("Sent", (await ReadAsync(retried, HttpStatusCode.OK)).Status);
        Assert.Single(setup.Factory.Email.SentTo(address));
    }

    // Tarjeta 529, CA-7: el detalle dice a qué correo saldrá el envío (el de la ficha del cliente), o null si no hay; lo lee todo lector.
    [Fact]
    public async Task TheDetailCarriesTheCustomerEmailOrNull()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = await SetClientEmailAsync(setup);
        var ready = await ReadyAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{ready.Id}";

        using var withEmail = await SendAsync(
            setup.Manager, HttpMethod.Get, url, evidence: "projects_quotation_detail_customer_email.json");
        using var asEstimator = await SendAsync(setup.Estimator, HttpMethod.Get, url);

        Assert.Equal(address, (await ReadAsync(withEmail, HttpStatusCode.OK)).CustomerEmail);
        Assert.Equal(address, (await ReadAsync(asEstimator, HttpStatusCode.OK)).CustomerEmail);

        // Sin correo, o con sólo espacios (la misma regla del envío), es null y la clave sigue en la respuesta.
        await SetClientEmailAsync(setup, withEmail: false);
        using var withoutEmail = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var withoutBody = await JsonOfAsync(withoutEmail, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, withoutBody.GetProperty("customerEmail").ValueKind);
        Assert.Equal(
            1, await ExecuteSqlAsync(setup.Factory, $"UPDATE customers.customers SET email = '   ' WHERE id = '{setup.ClientId}'"));
        using var blankEmail = await SendAsync(setup.Manager, HttpMethod.Get, url);
        Assert.Null((await ReadAsync(blankEmail, HttpStatusCode.OK)).CustomerEmail);
    }

    // CA-3: el proveedor rechaza el correo: la cotización vuelve a su estado, el enlace que alcanzó a salir queda revocado y se reintenta.
    [Fact]
    public async Task ARejectedEmailGoesBackRevokesTheLinkAndCanBeRetried()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup);
        setup.Factory.Email.FailFor(address);

        using var failed = await PostSendAsync(setup, ready, evidence: "projects_quotation_send_email_failed.json");

        await ProblemAsync(failed, HttpStatusCode.BadGateway, "quotation.project.email_failed");
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Draft, ready.Version + 2), (stored.Status, stored.Version));
        Assert.Null(stored.SentAt);
        var attempt = Assert.Single(setup.Factory.Email.AttemptsTo(address));
        Assert.Empty(setup.Factory.Email.SentTo(address));
        var link = Assert.Single(await LinksOfAsync(setup.Factory, ready.Id));
        Assert.Equal(Sha256Of(TokenOf(attempt)), link.TokenHash);
        Assert.NotNull(link.RevokedAt);
        // El token que alcanzó a salir en el correo fallido ya no abre nada.
        using var visitor = PublicProjectApprovalApiTests.PublicClient(setup.Factory);
        using var revoked = await PublicProjectApprovalApiTests.LookupAsync(
            visitor, await SlugOfAsync(setup.Factory, setup.TenantId), TokenOf(attempt));
        await ProblemAsync(revoked, HttpStatusCode.Conflict, "quotation.approval.closed");
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent", "SendFailed"], await HistoryOfAsync(setup.Factory, ready.Id));
        Assert.Empty(await EventsOfAsync(setup.Factory, SentEvent, ready.Id));

        setup.Factory.Email.StopFailing(address);
        using var retried = await PostSendAsync(setup, ready, version: ready.Version + 2);
        var sent = await ReadAsync(retried, HttpStatusCode.OK);
        Assert.Equal(("Sent", ready.Version + 3), (sent.Status, sent.Version));
        Assert.Single(setup.Factory.Email.SentTo(address));
        Assert.Single(await EventsOfAsync(setup.Factory, SentEvent, ready.Id));
        var links = await LinksOfAsync(setup.Factory, ready.Id);
        Assert.Equal([true, false], links.Select(candidate => candidate.RevokedAt is not null));
    }

    // CA-3: un reenvío rechazado deja la cotización enviada con su sentAt anterior; el enlace anterior quedó cerrado igual.
    [Fact]
    public async Task ARejectedResendKeepsItSentWithItsPreviousSentAt()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup);
        var first = await SentAsync(setup, ready);
        var storedBefore = await StoredAsync(setup.Factory, ready.Id);
        setup.Factory.Email.FailFor(address);

        using var failed = await PostSendAsync(setup, first);

        await ProblemAsync(failed, HttpStatusCode.BadGateway, "quotation.project.email_failed");
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Sent, first.Version + 2), (stored.Status, stored.Version));
        Assert.Equal(storedBefore.SentAt, stored.SentAt);
        var links = await LinksOfAsync(setup.Factory, ready.Id);
        Assert.Equal(2, links.Count);
        Assert.All(links, link => Assert.NotNull(link.RevokedAt));
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent", "Resent", "SendFailed"], await HistoryOfAsync(setup.Factory, ready.Id));
        Assert.Single(await EventsOfAsync(setup.Factory, SentEvent, ready.Id));
    }

    // CA-3: otro cambia la cotización mientras el correo rechazado está en camino: el deshacer cae por concurrencia, su cambio se
    // conserva, el enlace se revoca igual y la línea de tiempo no dice que la cotización quedó como estaba.
    [Fact]
    public async Task ARejectedEmailWhoseUndoLosesToAnotherChangeStillClosesTheLink()
    {
        await using var lease = await RentAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(lease.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup);
        setup.Factory.Email.FailFor(address);
        var reached = setup.Factory.Email.Hold(address);
        Task<HttpResponseMessage>? sending = null;

        try
        {
            sending = PostSendAsync(setup, ready);
            await reached.WaitAsync(TimeSpan.FromSeconds(60), Ct);
            using var edit = await SendAsync(
                setup.Manager,
                HttpMethod.Put,
                $"{QuotationsOf(setup.TenantId)}/{ready.Id}",
                new
                {
                    name = "Otro nombre",
                    clientRequest = "Otro pedido",
                    leadMemberId = setup.LeadId,
                    estimatorMemberId = setup.EstimatorId,
                    promisedOn = "2027-03-01",
                },
                ifMatch: (ready.Version + 1).ToString(CultureInfo.InvariantCulture));
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        }
        finally
        {
            setup.Factory.Email.Release(address);
        }

        using var response = await sending;

        await ProblemAsync(response, HttpStatusCode.BadGateway, "quotation.project.email_failed");
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Sent, ready.Version + 2), (stored.Status, stored.Version));
        Assert.Equal("Otro nombre", stored.ProjectPlan!.Name);
        var link = Assert.Single(await LinksOfAsync(setup.Factory, ready.Id));
        Assert.NotNull(link.RevokedAt);
        var history = await HistoryOfAsync(setup.Factory, ready.Id);
        Assert.Equal("SendFailed", history[^1]);
        Assert.Equal(
            "No se pudo enviar la cotización: el proveedor de correo rechazó el mensaje y no pudimos restaurarla. Revisa su estado antes de reintentar.",
            (await HistoryDetailsOfAsync(setup.Factory, ready.Id))[^1]);
        Assert.Empty(await EventsOfAsync(setup.Factory, SentEvent, ready.Id));
    }

    // El correo salió y el evento no se pudo guardar: «sin registrar», y el enlace sigue abierto porque el cliente ya lo tiene.
    [Fact]
    public async Task AnAcceptedEmailWhoseEventIsNotSavedIsUnrecorded()
    {
        await using var lease = await RentAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(lease.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup);
        setup.Factory.SaveFailure.FailWhenSaving = SentEvent;

        try
        {
            using var response = await PostSendAsync(setup, ready);

            await ProblemAsync(response, HttpStatusCode.UnprocessableEntity, "quotation.send.unrecorded");
        }
        finally
        {
            setup.Factory.SaveFailure.FailWhenSaving = null;
        }

        Assert.Single(setup.Factory.Email.SentTo(address));
        var stored = await StoredAsync(setup.Factory, ready.Id);
        Assert.Equal((QuotationStatus.Sent, ready.Version + 1), (stored.Status, stored.Version));
        var link = Assert.Single(await LinksOfAsync(setup.Factory, ready.Id));
        Assert.Null(link.RevokedAt);
        Assert.Empty(await EventsOfAsync(setup.Factory, SentEvent, ready.Id));
        // La línea de tiempo dice que el correo salió y no quedó registrado, para que nadie reenvíe sin revisar.
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent", "SendFailed"], await HistoryOfAsync(setup.Factory, ready.Id));
        Assert.Equal(
            "No se pudo enviar la cotización: el mensaje salió pero no pudimos registrar el envío. Revisa con el cliente antes de reintentar.",
            (await HistoryDetailsOfAsync(setup.Factory, ready.Id))[^1]);
    }

    // Un doble clic no manda dos correos: el segundo envío es 409 mientras el primero sigue en el canal.
    [Fact]
    public async Task TwoSendsAtOnceSendOneEmail()
    {
        await using var lease = await RentAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(lease.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup);
        var reached = setup.Factory.Email.Hold(address);
        Task<HttpResponseMessage>? first = null;

        try
        {
            first = PostSendAsync(setup, ready);
            await reached.WaitAsync(TimeSpan.FromSeconds(60), Ct);

            // Con la versión que dejó el primero (la pantalla que ya se refrescó): una pantalla con la versión vieja recibe 412 antes de
            // llegar al lease, que también evita el segundo correo.
            using var second = await PostSendAsync(
                setup, ready, version: ready.Version + 1, evidence: "projects_quotation_send_in_progress.json");

            await ProblemAsync(second, HttpStatusCode.Conflict, "quotation.send.in_progress");
            using var staleScreen = await PostSendAsync(setup, ready);
            await ProblemAsync(staleScreen, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        }
        finally
        {
            setup.Factory.Email.Release(address);
        }

        using var firstResponse = await first;
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Single(setup.Factory.Email.SentTo(address));
        Assert.Equal(ready.Version + 1, (await StoredAsync(setup.Factory, ready.Id)).Version);
        Assert.Single(await LinksOfAsync(setup.Factory, ready.Id));
    }

    // CA-6: el token sólo está en el correo. Con todo el log en Trace y capturado, tras enviar, consultar y aprobar no aparece en ningún
    // log, en el outbox, en la auditoría, en el historial ni en la fila de la cotización, y la base guarda el SHA-256.
    [Fact]
    public async Task TheTokenIsNowhereButInTheEmail()
    {
        // Host propio, fuera del pool: el log en Trace se arma al construir el host derivado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var address = (await SetClientEmailAsync(setup))!;
        var ready = await ReadyAsync(setup);
        var logs = new CapturingLoggerProvider();
        using var logged = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Logging:LogLevel:Default", "Trace");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
            builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(logs));
        });
        using var manager = logged.CreateClient();
        foreach (var header in setup.Manager.DefaultRequestHeaders)
        {
            manager.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
        }

        using var send = await SendAsync(
            manager, HttpMethod.Post, SendUrl(setup, ready), ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));
        var sent = await ReadAsync(send, HttpStatusCode.OK);
        var token = TokenOf(Assert.Single(factory.Email.SentTo(address)));
        var slug = await SlugOfAsync(factory, setup.TenantId);
        using var visitor = new HttpClient(logged.Server.CreateHandler(context => context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.50.0.21")))
        {
            BaseAddress = logged.Server.BaseAddress,
        };
        visitor.DefaultRequestHeaders.TryAddWithoutValidation("X-Real-IP", PublicProjectApprovalApiTests.NextIp());
        visitor.DefaultRequestHeaders.TryAddWithoutValidation("X-Qep-Client", "web");
        using var lookup = await PublicProjectApprovalApiTests.LookupAsync(visitor, slug, token);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        using var approve = await PublicProjectApprovalApiTests.PublicApproveAsync(visitor, slug, token);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        // El correo sí lleva el token, y es lo único.
        Assert.Contains(token, Assert.Single(factory.Email.SentTo(address)).TextBody, StringComparison.Ordinal);
        Assert.NotEmpty(logs.Entries);
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(token, StringComparison.Ordinal));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            var outbox = await dbContext.Outbox.AsNoTracking().Select(message => message.PayloadJson).ToListAsync(Ct);
            Assert.NotEmpty(outbox);
            Assert.DoesNotContain(outbox, payload => payload.Contains(token, StringComparison.Ordinal));
        }

        var hash = Convert.ToHexStringLower(Sha256Of(token));
        Assert.Equal(
            [$"{hash}"],
            await TextsAsync(
                connectionString,
                $"SELECT encode(token_hash, 'hex') FROM quotations.project_approval_links WHERE quotation_id = '{ready.Id}'"));
        foreach (var sql in new[]
                 {
                     $"SELECT l::text FROM quotations.project_approval_links l WHERE l.quotation_id = '{ready.Id}'",
                     $"SELECT q::text FROM quotations.quotations q WHERE q.id = '{ready.Id}'",
                     $"SELECT h::text FROM quotations.quotation_history h WHERE h.quotation_id = '{ready.Id}'",
                     "SELECT e::text FROM audit.entries e",
                     "SELECT m::text FROM platform.request_failures m",
                 })
        {
            Assert.DoesNotContain(await TextsAsync(connectionString, sql), text => text.Contains(token, StringComparison.Ordinal));
        }

        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent", "Approved"], await HistoryOfAsync(factory, ready.Id));
        Assert.Equal(ready.Version + 2, (await StoredAsync(factory, ready.Id)).Version);
        Assert.NotNull(sent.SentAt);
    }

    private static async Task<IReadOnlyList<string>> TextsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    // El contrato de la ruta: If-Match, etapa, estado, huecos de precio, quién la llama y el módulo.
    [Fact]
    public async Task SendingNeedsIfMatchReadyAndWhoManages()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        await SetClientEmailAsync(setup);
        var ready = await ReadyAsync(setup);

        // If-Match: sin él 428, con una versión vieja 412, y no sale ningún correo.
        using var withoutIfMatch = await SendAsync(setup.Manager, HttpMethod.Post, SendUrl(setup, ready));
        await ProblemAsync(withoutIfMatch, HttpStatusCode.PreconditionRequired, "precondition.if_match_required");
        using var stale = await PostSendAsync(setup, ready, version: ready.Version - 1);
        await ProblemAsync(stale, HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        Assert.Empty(await LinksOfAsync(setup.Factory, ready.Id));

        // Etapa: en «precio» no se envía.
        var pricing = await InPricingAsync(setup);
        using var inPricing = await PostSendAsync(setup, pricing, evidence: "projects_quotation_send_stage_invalid.json");
        await ProblemAsync(inPricing, HttpStatusCode.UnprocessableEntity, "quotation.project.stage_invalid");

        // Huecos de precio: «lista» con huecos sólo existe por SQL.
        var gaps = await InPricingAsync(setup);
        var savedWithGaps = await SavePricingAsync(setup, gaps, setup.Prototype.PricingBody());
        var plan = (await StoredAsync(setup.Factory, savedWithGaps.Id)).ProjectPlan!;
        await SeedProjectPlanAsync(setup.Factory, savedWithGaps.Id, plan with { Stage = ProjectQuotationStage.Ready });
        using var withGaps = await PostSendAsync(setup, savedWithGaps);
        var problem = await ProblemAsync(withGaps, HttpStatusCode.UnprocessableEntity, "quotation.project.pricing_incomplete");
        Assert.Contains(
            "BillingAccountMissing",
            problem.GetProperty("missing").EnumerateArray().Select(gap => gap.GetProperty("code").GetString()));

        // Estado: aprobada o anulada no se envía.
        var approvedSource = await ReadyAsync(setup);
        using var approve = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{approvedSource.Id}/approve",
            new { approvedOn = InDays(0), channel = "Phone", acceptedOptionalPhaseIds = Array.Empty<Guid>() },
            ifMatch: approvedSource.Version.ToString(CultureInfo.InvariantCulture));
        var approved = await ReadAsync(approve, HttpStatusCode.OK);
        using var sendApproved = await PostSendAsync(setup, approved);
        await ProblemAsync(sendApproved, HttpStatusCode.UnprocessableEntity, "quotation.quotation.not_editable");
        var voidSource = await ReadyAsync(setup);
        using var voided = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{voidSource.Id}/void",
            ifMatch: voidSource.Version.ToString(CultureInfo.InvariantCulture));
        var voidedQuotation = await ReadAsync(voided, HttpStatusCode.OK);
        using var sendVoided = await PostSendAsync(setup, voidedQuotation);
        await ProblemAsync(sendVoided, HttpStatusCode.UnprocessableEntity, "quotation.quotation.not_editable");

        // Quién: el estimador (sólo lee) y otra empresa en la ruta son 403.
        using var byEstimator = await PostSendAsync(setup, ready, client: setup.Estimator);
        Assert.Equal(HttpStatusCode.Forbidden, byEstimator.StatusCode);
        using var otherTenant = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(Guid.CreateVersion7())}/{ready.Id}/send",
            ifMatch: ready.Version.ToString(CultureInfo.InvariantCulture));
        await ProblemAsync(otherTenant, HttpStatusCode.Forbidden, "authorization.denied");

        // Módulo apagado: 403 con su código.
        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Projects);
        using var moduleOff = await PostSendAsync(setup, ready);
        await ProblemAsync(moduleOff, HttpStatusCode.Forbidden, "tenancy.module_not_enabled");
        Assert.Empty(await LinksOfAsync(setup.Factory, ready.Id));
        Assert.Equal(QuotationStatus.Draft, (await StoredAsync(setup.Factory, ready.Id)).Status);
    }
}
