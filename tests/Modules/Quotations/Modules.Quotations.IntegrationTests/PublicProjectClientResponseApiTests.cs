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

    // R4: aprobar después de pedir cambios gana.
    [Fact]
    public async Task ApprovingAfterAskingForChangesWins()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var client = PublicClient(setup.Factory);
        await PageAsync(ChangesAsync(client, sent.Slug, sent.Token, "Quitar la app móvil"));

        var approved = await PageAsync(PublicApproveAsync(client, sent.Slug, sent.Token));

        Assert.Equal("Approved", approved.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, approved.GetProperty("clientResponse").ValueKind);
        Assert.Contains(
            "El cliente pidió cambios: Quitar la app móvil", await HistoryDetailsOfAsync(setup.Factory, sent.Quotation.Id));
    }

    // R3: editar o volver a enviar limpia la respuesta en la consola y en el enlace nuevo; el historial la conserva.
    [Fact]
    public async Task EditingOrResendingClearsTheAnswerAndTheHistoryKeepsIt()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var other = await ProjectPricingSupport.SetUpAsync(setup.Factory);
        using var ___ = other.Manager;
        using var ____ = other.Estimator;
        using var client = PublicClient(setup.Factory);

        static (string? Answer, string? Comment)? ConsoleAnswerOf(JsonElement quotation)
        {
            var response = quotation.GetProperty("clientResponse");
            return response.ValueKind == JsonValueKind.Null
                ? null
                : (response.GetProperty("answer").GetString(), response.GetProperty("comment").GetString());
        }

        async Task<JsonElement> ConsoleAsync(string url)
        {
            using var response = await SendAsync(setup.Manager, HttpMethod.Get, url);
            return await JsonOfAsync(response, HttpStatusCode.OK);
        }

        async Task AssertConsoleAsync(Guid quotationId, (string? Answer, string? Comment)? expected)
        {
            var detail = await ConsoleAsync($"{QuotationsOf(setup.TenantId)}/{quotationId}");
            var list = await ConsoleAsync(QuotationsOf(setup.TenantId));
            var row = Assert.Single(
                list.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == quotationId);
            Assert.Equal(expected, ConsoleAnswerOf(detail));
            Assert.Equal(expected, ConsoleAnswerOf(row));
        }

        var edited = await SentToTheClientAsync(setup);
        await PageAsync(ChangesAsync(client, edited.Slug, edited.Token, "Quitar la app móvil"));
        await AssertConsoleAsync(edited.Quotation.Id, ("ChangesRequested", "Quitar la app móvil"));

        // Otra empresa no ve nada: ni la cotización por su ruta ni la fila en la lista propia.
        using var foreign = await SendAsync(
            other.Manager, HttpMethod.Get, $"{QuotationsOf(setup.TenantId)}/{edited.Quotation.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        using var foreignList = await SendAsync(other.Manager, HttpMethod.Get, QuotationsOf(other.TenantId));
        Assert.Empty((await JsonOfAsync(foreignList, HttpStatusCode.OK)).GetProperty("items").EnumerateArray());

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
            ifMatch: (edited.Quotation.Version + 1).ToString(CultureInfo.InvariantCulture));
        Assert.Null(ConsoleAnswerOf(await JsonOfAsync(edit, HttpStatusCode.OK)));
        await AssertConsoleAsync(edited.Quotation.Id, null);
        Assert.Contains(
            "El cliente pidió cambios: Quitar la app móvil", await HistoryDetailsOfAsync(setup.Factory, edited.Quotation.Id));

        var rejected = await SentToTheClientAsync(setup);
        await PageAsync(RejectAsync(client, rejected.Slug, rejected.Token, "Muy costosa"));
        await AssertConsoleAsync(rejected.Quotation.Id, ("Rejected", "Muy costosa"));

        // El proveedor rechaza el correo del reenvío: vuelve el envío anterior y con él la respuesta.
        setup.Factory.Email.FailFor(rejected.Address);
        using var failed = await PostSendAsync(setup, rejected.Quotation, version: rejected.Quotation.Version + 1);
        await ProblemAsync(failed, HttpStatusCode.BadGateway, "quotation.project.email_failed");
        await AssertConsoleAsync(rejected.Quotation.Id, ("Rejected", "Muy costosa"));

        setup.Factory.Email.StopFailing(rejected.Address);
        using var resent = await PostSendAsync(setup, rejected.Quotation, version: rejected.Quotation.Version + 3);
        Assert.Null(ConsoleAnswerOf(await JsonOfAsync(resent, HttpStatusCode.OK)));
        await AssertConsoleAsync(rejected.Quotation.Id, null);
        var page = await PageAsync(
            LookupAsync(client, rejected.Slug, TokenOf(setup.Factory.Email.SentTo(rejected.Address)[^1])));
        Assert.Equal("Open", page.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("clientResponse").ValueKind);
        Assert.Contains(
            "El cliente rechazó la cotización: Muy costosa",
            await HistoryDetailsOfAsync(setup.Factory, rejected.Quotation.Id));
    }

    // Quien pide que entre algo más justo antes de un guardado, o entre las dos lecturas del enlace y la cotización.
    private sealed class Collisions
    {
        private Func<Task>? _beforeSave;
        private Func<Task>? _afterLinkRead;
        private int _pending;
        private string _sql = string.Empty;

        public void BeforeSave(Func<Task> other) => Volatile.Write(ref _beforeSave, other);

        public void AfterLinkRead(Func<Task> other) => Volatile.Write(ref _afterLinkRead, other);

        // Como un comentario de otra pestaña: la cotización cambia de versión y el enlace la sigue.
        public void LeavingTheLinkOpen(Guid quotationId, int times) =>
            Arm(
                $"UPDATE quotations.quotations SET version = version + 1 WHERE id = '{quotationId}'; "
                + $"UPDATE quotations.project_approval_links SET quotation_version = quotation_version + 1 WHERE quotation_id = '{quotationId}'",
                times);

        // Como una edición: cambia la versión y el enlace queda atrás.
        public void ClosingTheLink(Guid quotationId) =>
            Arm($"UPDATE quotations.quotations SET version = version + 1 WHERE id = '{quotationId}'", 1);

        private void Arm(string sql, int times)
        {
            _sql = sql;
            Volatile.Write(ref _pending, times);
        }

        public async Task BeforeSaveAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            // Se suelta antes de llamarla: esa petición también puede guardar por aquí.
            if (Interlocked.Exchange(ref _beforeSave, null) is { } other)
            {
                await other();
                return;
            }

            if (Interlocked.Decrement(ref _pending) < 0)
            {
                return;
            }

            await using var connection = new NpgsqlConnection(
                services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase"));
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(_sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        public async Task AfterLinkReadAsync()
        {
            if (Interlocked.Exchange(ref _afterLinkRead, null) is { } other)
            {
                await other();
            }
        }
    }

    private sealed class CollidingUnitOfWork(IQuotationsUnitOfWork inner, Collisions collisions, IServiceProvider services)
        : IQuotationsUnitOfWork
    {
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            await collisions.BeforeSaveAsync(services, cancellationToken);
            return await inner.SaveChangesAsync(cancellationToken);
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            inner.BeginTransactionAsync(cancellationToken);

        public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
            inner.HoldCustomerReferenceAsync(tenantId, customerId, cancellationToken);

        public void DiscardPendingChanges() => inner.DiscardPendingChanges();
    }

    private sealed class InterleavedLinkRepository(IProjectApprovalLinkRepository inner, Collisions collisions)
        : IProjectApprovalLinkRepository
    {
        public async Task<ProjectApprovalLink?> FindByTokenHashAsync(
            Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken)
        {
            var link = await inner.FindByTokenHashAsync(tenantId, tokenHash, cancellationToken);
            await collisions.AfterLinkReadAsync();
            return link;
        }

        public Task<ProjectApprovalLink?> FindUntrackedByTokenHashAsync(
            Guid tenantId, byte[] tokenHash, CancellationToken cancellationToken) =>
            inner.FindUntrackedByTokenHashAsync(tenantId, tokenHash, cancellationToken);

        public Task<IReadOnlyList<ProjectApprovalLink>> ListUnrevokedAsync(
            Guid tenantId, QuotationId quotationId, CancellationToken cancellationToken) =>
            inner.ListUnrevokedAsync(tenantId, quotationId, cancellationToken);

        public void Add(ProjectApprovalLink link) => inner.Add(link);

        public Task RevokeAsync(Guid tenantId, Guid linkId, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.RevokeAsync(tenantId, linkId, now, cancellationToken);

        public Task RecordViewAsync(Guid tenantId, Guid linkId, DateTimeOffset viewedAt, CancellationToken cancellationToken) =>
            inner.RecordViewAsync(tenantId, linkId, viewedAt, cancellationToken);

        public Task<IReadOnlyDictionary<Guid, ProjectQuotationViews>> ListViewsAsync(
            Guid tenantId, IReadOnlyCollection<QuotationId> quotationIds, CancellationToken cancellationToken) =>
            inner.ListViewsAsync(tenantId, quotationIds, cancellationToken);
    }

    private static void Decorate<T>(IServiceCollection services, Func<T, IServiceProvider, T> wrap)
        where T : class
    {
        var real = services.Single(service => service.ServiceType == typeof(T)).ImplementationType!;
        services.RemoveAll<T>();
        services.AddScoped<T>(provider => wrap((T)ActivatorUtilities.CreateInstance(provider, real), provider));
    }

    // Una base propia con el host sin decorar y otro derivado sobre ella, el de las carreras.
    private sealed class Race : IAsyncDisposable
    {
        private readonly TestDatabase _database;

        private Race(TestDatabase database, QepApiFactory factory)
        {
            _database = database;
            Factory = factory;
            Colliding = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                Decorate<IQuotationsUnitOfWork>(services, (inner, provider) => new CollidingUnitOfWork(inner, Collisions, provider));
                Decorate<IProjectApprovalLinkRepository>(services, (inner, _) => new InterleavedLinkRepository(inner, Collisions));
            }));
        }

        public Collisions Collisions { get; } = new();

        public QepApiFactory Factory { get; }

        public WebApplicationFactory<Program> Colliding { get; }

        public static async Task<Race> StartAsync()
        {
            var database = await StartDatabaseAsync();
            QepApiFactory? factory = null;
            try
            {
                factory = new QepApiFactory(database.GetConnectionString());
                return new Race(database, factory);
            }
            catch
            {
                try
                {
                    if (factory is not null)
                    {
                        await factory.DisposeAsync();
                    }
                }
                finally
                {
                    await database.DisposeAsync();
                }

                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Colliding.DisposeAsync();
                await Factory.DisposeAsync();
            }
            finally
            {
                await _database.DisposeAsync();
            }
        }
    }

    private static HttpClient VisitorOf(WebApplicationFactory<Program> factory, bool withClientHeader = true)
    {
        var client = new HttpClient(factory.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IngressNode))
        {
            BaseAddress = factory.Server.BaseAddress,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Real-IP", NextIp());
        if (withClientHeader)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Qep-Client", "web");
        }

        return client;
    }

    private static HttpClient ManagerOf(WebApplicationFactory<Program> factory, Setup setup)
    {
        var manager = factory.CreateClient();
        foreach (var header in setup.Manager.DefaultRequestHeaders)
        {
            manager.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
        }

        return manager;
    }

    private static Task<HttpResponseMessage> ManualApproveAsync(HttpClient manager, Setup setup, ProjectQuotationDto quotation) =>
        SendAsync(
            manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{quotation.Id}/approve",
            new { approvedOn = InDays(0), channel = "Phone", acceptedOptionalPhaseIds = Array.Empty<Guid>() },
            ifMatch: quotation.Version.ToString(CultureInfo.InvariantCulture));

    [Fact]
    public async Task AnApprovalThatCollidesWithACommentIsRetried()
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var colliding = VisitorOf(race.Colliding);
        using var other = PublicClient(race.Factory);
        race.Collisions.BeforeSave(async () => await PageAsync(ChangesAsync(other, sent.Slug, sent.Token, "Otra pestaña")));

        var page = await PageAsync(PublicApproveAsync(colliding, sent.Slug, sent.Token));

        Assert.Equal("Approved", page.GetProperty("state").GetString());
        Assert.Equal(QuotationStatus.Approved, (await StoredAsync(race.Factory, sent.Quotation.Id)).Status);
        Assert.Single(await EventsOfAsync(race.Factory, ApprovedEvent, sent.Quotation.Id));
        Assert.Single(await HistoryOfAsync(race.Factory, sent.Quotation.Id), entry => entry == "Approved");
    }

    [Fact]
    public async Task AnApprovalThatReadsTheLinkBeforeACommentStillSavesTheQuotation()
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var colliding = VisitorOf(race.Colliding);
        using var other = PublicClient(race.Factory);
        race.Collisions.AfterLinkRead(async () => await PageAsync(ChangesAsync(other, sent.Slug, sent.Token, "Otra pestaña")));

        var page = await PageAsync(PublicApproveAsync(colliding, sent.Slug, sent.Token));

        Assert.Equal("Approved", page.GetProperty("state").GetString());
        Assert.Equal(QuotationStatus.Approved, (await StoredAsync(race.Factory, sent.Quotation.Id)).Status);
    }

    [Theory]
    [InlineData("request-changes")]
    [InlineData("approve")]
    public async Task ThreeCollisionsWithTheLinkStillOpenAre412(string route)
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        using var colliding = VisitorOf(race.Colliding);
        Task<HttpResponseMessage> ActAsync() => route == "approve"
            ? PublicApproveAsync(colliding, sent.Slug, sent.Token)
            : ChangesAsync(colliding, sent.Slug, sent.Token, "Quitar la app móvil");

        race.Collisions.LeavingTheLinkOpen(sent.Quotation.Id, times: 3);
        await ExpectAsync(ActAsync(), HttpStatusCode.PreconditionFailed, "concurrency.conflict");

        var untouched = await StoredAsync(race.Factory, sent.Quotation.Id);
        Assert.Equal((QuotationStatus.Sent, sent.Quotation.Version + 3), (untouched.Status, untouched.Version));
        Assert.Null(untouched.ProjectClientResponse);
        Assert.Equal(["Created", "ScopeSubmitted", "MarkedReady", "Sent"], await HistoryOfAsync(race.Factory, sent.Quotation.Id));
        Assert.Empty(await EventsOfAsync(race.Factory, ApprovedEvent, sent.Quotation.Id));
        Assert.Empty(await EventsOfAsync(race.Factory, RespondedEvent, sent.Quotation.Id));

        race.Collisions.LeavingTheLinkOpen(sent.Quotation.Id, times: 2);
        var page = await PageAsync(ActAsync());

        Assert.Equal(route == "approve" ? "Approved" : "Open", page.GetProperty("state").GetString());
        Assert.Equal(sent.Quotation.Version + 6, (await StoredAsync(race.Factory, sent.Quotation.Id)).Version);

        var closed = await SentToTheClientAsync(setup);
        race.Collisions.ClosingTheLink(closed.Quotation.Id);
        await ExpectClosedAsync(route == "approve"
            ? PublicApproveAsync(colliding, closed.Slug, closed.Token)
            : ChangesAsync(colliding, closed.Slug, closed.Token, "Quitar la app móvil"));
    }

    // CA-2: a la vez queda una sola respuesta final.
    [Fact]
    public async Task ApprovingAndRejectingAtOnceLeavesOne()
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;

        var atOnce = await SentToTheClientAsync(setup);
        using var one = PublicClient(race.Factory);
        using var two = PublicClient(race.Factory);
        var both = await Task.WhenAll(
            PublicApproveAsync(one, atOnce.Slug, atOnce.Token), RejectAsync(two, atOnce.Slug, atOnce.Token));
        try
        {
            Assert.Single(both, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(both, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in both)
            {
                response.Dispose();
            }
        }

        await AssertOneFinalAnswerAsync(race.Factory, atOnce.Quotation.Id);

        // Gana aprobar: el rechazo ya había leído y choca.
        using var colliding = VisitorOf(race.Colliding);
        using var other = PublicClient(race.Factory);
        var approveWins = await SentToTheClientAsync(setup);
        race.Collisions.BeforeSave(
            async () => await PageAsync(PublicApproveAsync(other, approveWins.Slug, approveWins.Token)));
        await ExpectClosedAsync(RejectAsync(colliding, approveWins.Slug, approveWins.Token));
        Assert.Equal(QuotationStatus.Approved, (await StoredAsync(race.Factory, approveWins.Quotation.Id)).Status);
        await AssertOneFinalAnswerAsync(race.Factory, approveWins.Quotation.Id);

        // Gana rechazar.
        var rejectWins = await SentToTheClientAsync(setup);
        race.Collisions.BeforeSave(async () => await PageAsync(RejectAsync(other, rejectWins.Slug, rejectWins.Token)));
        await ExpectClosedAsync(PublicApproveAsync(colliding, rejectWins.Slug, rejectWins.Token));
        Assert.Equal(QuotationStatus.Sent, (await StoredAsync(race.Factory, rejectWins.Quotation.Id)).Status);
        await AssertOneFinalAnswerAsync(race.Factory, rejectWins.Quotation.Id);

        // Contra la aprobación a mano: la página pierde con 409 y la consola con 412.
        var manualWins = await SentToTheClientAsync(setup);
        race.Collisions.BeforeSave(async () =>
        {
            using var manual = await ManualApproveAsync(setup.Manager, setup, manualWins.Quotation);
            Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
        });
        await ExpectClosedAsync(RejectAsync(colliding, manualWins.Slug, manualWins.Token));
        await AssertOneFinalAnswerAsync(race.Factory, manualWins.Quotation.Id);

        var pageWins = await SentToTheClientAsync(setup);
        using var collidingManager = ManagerOf(race.Colliding, setup);
        race.Collisions.BeforeSave(async () => await PageAsync(RejectAsync(other, pageWins.Slug, pageWins.Token)));
        await ExpectAsync(
            ManualApproveAsync(collidingManager, setup, pageWins.Quotation), HttpStatusCode.PreconditionFailed, "concurrency.conflict");
        await AssertOneFinalAnswerAsync(race.Factory, pageWins.Quotation.Id);
    }

    // O quedó aprobada sin respuesta vigente, o enviada con el rechazo vigente; y un solo evento entre los dos.
    private static async Task AssertOneFinalAnswerAsync(QepApiFactory factory, Guid quotationId)
    {
        var stored = await StoredAsync(factory, quotationId);
        var approved = stored.ProjectApproval is not null;
        var rejected = stored.ActiveProjectClientResponse() is { Answer: ProjectClientAnswer.Rejected };
        Assert.True(approved ^ rejected, $"approved: {approved}, rejected: {rejected}");
        var events = (await EventsOfAsync(factory, ApprovedEvent, quotationId)).Count
                     + (await EventsOfAsync(factory, RespondedEvent, quotationId)).Count;
        Assert.Equal(1, events);
    }

    // CA-3: reenviada (el enlace viejo queda revocado), editada, anulada, aprobada a mano, vencida sin barrido y ya vencida.
    [Fact]
    public async Task ALinkThatIsNoLongerOpenTakesNoAnswer()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;

        async Task AssertTakesNoAnswerAsync(Sent sent)
        {
            // Un visitante por caso: con uno solo, los doce envíos pasan el cupo de 10 por minuto y saldría un 429.
            using var client = PublicClient(setup.Factory);
            await ExpectClosedAsync(ChangesAsync(client, sent.Slug, sent.Token, "Quitar la app móvil"));
            await ExpectClosedAsync(RejectAsync(client, sent.Slug, sent.Token, "No"));
            Assert.Empty(await EventsOfAsync(setup.Factory, RespondedEvent, sent.Quotation.Id));
            var history = await HistoryOfAsync(setup.Factory, sent.Quotation.Id);
            Assert.DoesNotContain("ClientChangesRequested", history);
            Assert.DoesNotContain("ClientRejected", history);
            Assert.Null((await StoredAsync(setup.Factory, sent.Quotation.Id)).ProjectClientResponse);
        }

        var resent = await SentToTheClientAsync(setup);
        using var again = await PostSendAsync(setup, resent.Quotation);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        await AssertTakesNoAnswerAsync(resent);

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
        await AssertTakesNoAnswerAsync(edited);

        var voided = await SentToTheClientAsync(setup);
        using var voidResponse = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"{QuotationsOf(setup.TenantId)}/{voided.Quotation.Id}/void",
            ifMatch: voided.Quotation.Version.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, voidResponse.StatusCode);
        await AssertTakesNoAnswerAsync(voided);

        var manual = await SentToTheClientAsync(setup);
        using var approve = await ManualApproveAsync(setup.Manager, setup, manual.Quotation);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        await AssertTakesNoAnswerAsync(manual);

        var pastValidity = await SentToTheClientAsync(setup);
        await SetValidUntilAsync(setup, pastValidity.Quotation.Id, InDays(-1));
        await AssertTakesNoAnswerAsync(pastValidity);

        var expired = await SentToTheClientAsync(setup);
        await ExecuteSqlAsync(
            setup.Factory, $"UPDATE quotations.quotations SET valid_until = '2020-01-01' WHERE id = '{expired.Quotation.Id}'");
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IQuotationExpirationProcessor>().ExpirePastDueQuotationsAsync(Ct);
        }

        Assert.Equal(QuotationStatus.Expired, (await StoredAsync(setup.Factory, expired.Quotation.Id)).Status);
        await AssertTakesNoAnswerAsync(expired);
    }

    [Fact]
    public async Task EveryUnknownTokenIsTheSame404()
    {
        var factory = await sharedHost.StartTestAsync();
        var own = await SentToTheClientAsync(await ProjectPricingSupport.SetUpAsync(factory));
        var other = await SentToTheClientAsync(await ProjectPricingSupport.SetUpAsync(factory));
        var withoutModule = await SentToTheClientAsync(await ProjectPricingSupport.SetUpAsync(factory));
        using var _ = own.Setup.Manager;
        using var __ = other.Setup.Manager;
        using var ___ = withoutModule.Setup.Manager;
        await DisableModuleAsync(factory, withoutModule.Setup.TenantId, Modules.Tenancy.Domain.TenantModuleKeys.Projects);
        var cases = new (string Slug, string? Token)[]
        {
            (own.Slug, own.Token[..42]),
            (own.Slug, PublicLinkTokens.NewToken()),
            (own.Slug, null),
            (own.Slug, other.Token),
            (other.Slug, own.Token),
            ("no-existe-esta-empresa", own.Token),
            (withoutModule.Slug, withoutModule.Token),
        };

        string? expected = null;
        foreach (var (slug, token) in cases)
        {
            using var client = PublicClient(factory);
            foreach (var route in new[] { "request-changes", "reject" })
            {
                using var response = route == "reject"
                    ? await RejectAsync(client, slug, token)
                    : await ChangesAsync(client, slug, token, "Quitar la app móvil");

                var problem = await ProblemAsync(response, HttpStatusCode.NotFound, "quotation.approval.not_found");
                Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
                expected ??= WithoutTrace(problem);
                Assert.Equal(expected, WithoutTrace(problem));
            }
        }

        using var visitor = PublicClient(factory);
        var stillOpen = await PageAsync(LookupAsync(visitor, own.Slug, own.Token));
        Assert.Equal(JsonValueKind.Null, stillOpen.GetProperty("clientResponse").ValueKind);
    }

    [Fact]
    public async Task TheErrorsOfAnAnswerComeInOrder()
    {
        // Host propio: la prueba deriva uno con la autenticación real, que es donde corre la defensa CSRF.
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var closed = await SentToTheClientAsync(setup);
        using var client = PublicClient(factory);
        using var approve = await ManualApproveAsync(setup.Manager, setup, closed.Quotation);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        await ExpectClosedAsync(ChangesAsync(client, closed.Slug, closed.Token, null));

        var open = await SentToTheClientAsync(setup);
        using var withoutComment = await ChangesAsync(client, open.Slug, open.Token, "  ");
        var problem = await ProblemAsync(withoutComment, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["comment"], problem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));
        using var tooLong = await RejectAsync(client, open.Slug, open.Token, new string('a', 2001));
        var reasonProblem = await ProblemAsync(tooLong, HttpStatusCode.UnprocessableEntity, "validation.failed");
        Assert.Equal(["reason"], reasonProblem.GetProperty("errors").EnumerateObject().Select(entry => entry.Name));

        using var realAuth = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:UseDevelopmentStub", "false");
            builder.UseSetting("Authentication:Audience", "qep-quotations-public-tests");
        });
        using var withoutHeader = VisitorOf(realAuth, withClientHeader: false);
        foreach (var route in new[] { "request-changes", "reject" })
        {
            using var response = await PublicPostAsync(withoutHeader, open.Slug, route, new { token = open.Token });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal(open.Quotation.Version, (await StoredAsync(factory, open.Quotation.Id)).Version);
    }

    // 10 por minuto por IP entre aprobar, pedir cambios y rechazar.
    [Fact]
    public async Task TheThreeAnswersShareTheirLimit()
    {
        var factory = await sharedHost.StartTestAsync();
        using var visitor = PublicClient(factory);
        using var other = PublicClient(factory);
        var token = PublicLinkTokens.NewToken();
        const string slug = "no-existe-esta-empresa";

        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var allowed = (attempt % 3) switch
            {
                0 => await PublicApproveAsync(visitor, slug, token),
                1 => await ChangesAsync(visitor, slug, token, "Cambios"),
                _ => await RejectAsync(visitor, slug, token)
            };
            Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        }

        foreach (var route in new[] { "approve", "request-changes", "reject" })
        {
            using var limited = await PublicPostAsync(visitor, slug, route, new { token });
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.NotNull(limited.Headers.RetryAfter);
            Assert.Equal("no-store", limited.Headers.CacheControl?.ToString());
        }

        using var otherIp = await RejectAsync(other, slug, token);
        Assert.Equal(HttpStatusCode.NotFound, otherIp.StatusCode);
    }

    private const string LimitReached = "quotation.approval.changes_limit_reached";

    private static Task<int> SetChangeRequestCountAsync(QepApiFactory factory, Guid quotationId, int count) =>
        ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.project_approval_links SET change_request_count = {count} WHERE quotation_id = '{quotationId}'");

    private static async Task<int> ChangeRequestCountAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        return await dbContext.ProjectApprovalLinks
            .AsNoTracking()
            .Where(link => link.QuotationId == new QuotationId(quotationId) && link.RevokedAt == null)
            .Select(link => link.ChangeRequestCount)
            .SingleAsync(Ct);
    }

    // Spec 813: el tope es del enlace, así que cambiar de IP no lo salta; el pedido 21 no escribe nada y aprobar sigue valiendo.
    [Fact]
    public async Task ALinkTakesTwentyChangeRequestsWhateverTheIp()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);

        for (var block = 0; block < 4; block++)
        {
            // Un visitante nuevo cada cinco: así no se llega al cupo de 10 por minuto por IP.
            using var visitor = PublicClient(setup.Factory);
            for (var request = 1; request <= 5; request++)
            {
                await PageAsync(ChangesAsync(visitor, sent.Slug, sent.Token, $"Cambio {(block * 5) + request}"));
            }
        }

        using var another = PublicClient(setup.Factory);
        using var refused = await ChangesAsync(another, sent.Slug, sent.Token, "Cambio 21");

        await ProblemAsync(refused, HttpStatusCode.Conflict, LimitReached);
        Assert.Equal("no-store", refused.Headers.CacheControl?.ToString());
        Assert.Equal(sent.Quotation.Version + 20, (await StoredAsync(setup.Factory, sent.Quotation.Id)).Version);
        Assert.Equal(
            20, (await HistoryOfAsync(setup.Factory, sent.Quotation.Id)).Count(entry => entry == "ClientChangesRequested"));
        Assert.Equal(20, (await EventsOfAsync(setup.Factory, RespondedEvent, sent.Quotation.Id)).Count);
        Assert.Equal(20, (await AuditEntriesOfAsync(setup.Factory, sent.Quotation.Id, ChangesAudit)).Count);

        var approved = await PageAsync(PublicApproveAsync(another, sent.Slug, sent.Token));
        Assert.Equal("Approved", approved.GetProperty("state").GetString());
    }

    [Fact]
    public async Task TwoCommentsForTheLastPlaceLeaveOne()
    {
        await using var race = await Race.StartAsync();
        var setup = await ProjectPricingSupport.SetUpAsync(race.Factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        await SetChangeRequestCountAsync(race.Factory, sent.Quotation.Id, 19);
        using var colliding = VisitorOf(race.Colliding);
        using var other = PublicClient(race.Factory);
        race.Collisions.BeforeSave(async () => await PageAsync(ChangesAsync(other, sent.Slug, sent.Token, "Otra pestaña")));

        await ExpectAsync(
            ChangesAsync(colliding, sent.Slug, sent.Token, "Quitar la app móvil"), HttpStatusCode.Conflict, LimitReached);

        Assert.Equal(sent.Quotation.Version + 1, (await StoredAsync(race.Factory, sent.Quotation.Id)).Version);
        Assert.Single(await EventsOfAsync(race.Factory, RespondedEvent, sent.Quotation.Id));
        Assert.Single(await HistoryOfAsync(race.Factory, sent.Quotation.Id), entry => entry == "ClientChangesRequested");
        Assert.Equal(20, await ChangeRequestCountAsync(race.Factory, sent.Quotation.Id));
    }

    [Fact]
    public async Task ResendingGivesTheNewLinkItsOwnLimit()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        await SetChangeRequestCountAsync(setup.Factory, sent.Quotation.Id, 20);
        using var client = PublicClient(setup.Factory);
        await ExpectAsync(
            ChangesAsync(client, sent.Slug, sent.Token, "Quitar la app móvil"), HttpStatusCode.Conflict, LimitReached);

        using var resent = await PostSendAsync(setup, sent.Quotation);
        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        var newToken = TokenOf(setup.Factory.Email.SentTo(sent.Address)[^1]);

        var page = await PageAsync(ChangesAsync(client, sent.Slug, newToken, "Quitar la app móvil"));
        Assert.Equal(("Open", "ChangesRequested", "Quitar la app móvil"), AnswerOf(page));
        await ExpectClosedAsync(ChangesAsync(client, sent.Slug, sent.Token, "Otro cambio"));
    }

    // CA-1: el texto se guarda tal cual, como texto plano, y no aparece en los logs, el outbox, la auditoría ni las fallas.
    [Fact]
    public async Task TheTextOfTheClientIsPlainAndNowhereElse()
    {
        // Host propio, fuera del pool: el log en Trace se arma al construir el host derivado.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        var setup = await ProjectPricingSupport.SetUpAsync(factory);
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var sent = await SentToTheClientAsync(setup);
        var logs = new CapturingLoggerProvider();
        using var logged = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Logging:LogLevel:Default", "Trace");
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
            builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(logs));
        });
        using var visitor = VisitorOf(logged);
        const string marker = "7f3a-cambios";
        const string text = "<b>7f3a-cambios</b> & \"más\"";
        const string longMarker = "9c2e-largo";

        var page = await PageAsync(ChangesAsync(visitor, sent.Slug, sent.Token, text));
        await ExpectAsync(
            ChangesAsync(visitor, sent.Slug, sent.Token, longMarker + new string('a', 2000)),
            HttpStatusCode.UnprocessableEntity,
            "validation.failed");

        Assert.Equal(("Open", "ChangesRequested", text), AnswerOf(page));
        Assert.Equal(text, (await StoredAsync(factory, sent.Quotation.Id)).ProjectClientResponse!.Comment);
        Assert.Equal($"El cliente pidió cambios: {text}", (await HistoryDetailsOfAsync(factory, sent.Quotation.Id))[^1]);
        Assert.NotEmpty(logs.Entries);
        foreach (var secret in new[] { marker, longMarker })
        {
            Assert.DoesNotContain(logs.Entries, entry => entry.Contains(secret, StringComparison.Ordinal));
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
                var outbox = await dbContext.Outbox.AsNoTracking().Select(message => message.PayloadJson).ToListAsync(Ct);
                Assert.NotEmpty(outbox);
                Assert.DoesNotContain(outbox, payload => payload.Contains(secret, StringComparison.Ordinal));
            }

            foreach (var sql in new[] { "SELECT e::text FROM audit.entries e", "SELECT m::text FROM platform.request_failures m" })
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(Ct);
                await using var command = new NpgsqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(Ct);
                while (await reader.ReadAsync(Ct))
                {
                    Assert.DoesNotContain(secret, reader.GetString(0), StringComparison.Ordinal);
                }
            }
        }
    }
}
