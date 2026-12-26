using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;
using static Modules.Projects.IntegrationTests.SendProjectPreInvoiceApiTests;

namespace Modules.Projects.IntegrationTests;

/// <summary>La página pública de la prefactura por HTTP contra Postgres (spec 2026-12-23, tarjeta 662): sin sesión, con el token que sale del
/// correo. La prefactura es la del anticipo del proyecto de precio fijo de la siembra, enviada al cliente.</summary>
public sealed partial class PublicProjectPreInvoiceApiTests
{
    private const string Slug = "projects-api-tests";
    private const string Responded = "projects.pre_invoice.responded";
    private static readonly IPAddress IngressNode = IPAddress.Parse("10.50.0.21");
    private static int _nextIp;

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase)]
    private static partial Regex AnyId();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Una IP de visitante distinta en cada llamada (198.18.0.0/15, reservada para pruebas): así nadie gasta el cupo de otro.
    private static string NextIp()
    {
        var next = Interlocked.Increment(ref _nextIp);
        return $"198.18.{next / 250}.{(next % 250) + 1}";
    }

    // Como la página de la SPA: sin sesión, con X-Qep-Client y llegando desde el ingress de confianza con la IP del visitante.
    private static HttpClient PublicClient(WebApplicationFactory<Program> factory, string? visitorIp = null, bool clientHeader = true)
    {
        var client = new HttpClient(factory.Server.CreateHandler(context => context.Connection.RemoteIpAddress = IngressNode))
        {
            BaseAddress = factory.Server.BaseAddress,
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Real-IP", visitorIp ?? NextIp());
        if (clientHeader)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Qep-Client", "web");
        }

        return client;
    }

    private static string PublicUrl(string slug, string route) => $"/api/v1/public/projects/{slug}/pre-invoice/{route}";

    private static async Task<HttpResponseMessage> PostAsync(
        WebApplicationFactory<Program> factory, string route, object body, string slug = Slug, HttpClient? client = null)
    {
        using var own = client is null ? PublicClient(factory) : null;
        return await (client ?? own!).PostAsJsonAsync(PublicUrl(slug, route), body, Ct);
    }

    private static Task<HttpResponseMessage> LookupAsync(WebApplicationFactory<Program> factory, string? token) =>
        PostAsync(factory, "lookup", new { token });

    private static Task<HttpResponseMessage> AcceptAsync(WebApplicationFactory<Program> factory, string? token) =>
        PostAsync(factory, "accept", new { token });

    private static Task<HttpResponseMessage> ChangesAsync(
        WebApplicationFactory<Program> factory, string? token, string? comment = "Falta la orden de compra") =>
        PostAsync(factory, "request-changes", new { token, comment });

    private static async Task<JsonElement> PageAsync(HttpResponseMessage response)
    {
        using (response)
        {
            return await JsonOfAsync(response);
        }
    }

    private static Task<(PostgreSqlContainer Database, QepApiFactory Factory, RecordingEmailChannel Email)> OpenPageAsync(
        Action<IServiceCollection>? services = null, Action<IWebHostBuilder>? host = null) =>
        OpenWithChannelAsync(
            services: services,
            host: builder =>
            {
                builder.UseSetting("ForwardedHeaders:KnownNetworks:0", "10.50.0.0/24");
                host?.Invoke(builder);
            });

    // Envía la prefactura del cobro tal como está y devuelve el token del correo.
    private static async Task<string> SendTokenAsync(Marked marked, JsonElement charge, RecordingEmailChannel email)
    {
        await SentAsync(marked, charge);
        return TokenOf(email.Sent.Last());
    }

    private static async Task<JsonElement> PostOnChargeAsync(Marked marked, string suffix, object? body, long version)
    {
        using var response = await SendAsync(
            marked.Biller, HttpMethod.Post, $"{ChargeUrl(marked.ProjectId, marked.ChargeId)}/{suffix}", body, ifMatch: IfMatch(version));
        return await JsonOfAsync(response);
    }

    private static async Task<int> CountSystemResponsesAsync(QepApiFactory factory) =>
        (await TextsAsync(factory, $"SELECT actor_type FROM audit.entries WHERE action = '{Responded}' AND actor_type = 'System'")).Count;

    private static async Task<string> CodeAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);
            return (await ProblemOfAsync(response)).Code!;
        }
    }

    // Un 404 sin lo que cambia entre dos iguales: el rastreo y la ruta.
    private static async Task<string> NotFoundBodyAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            using var document = JsonDocument.Parse(await BodyAsync(response));
            return JsonSerializer.Serialize(
                document.RootElement.EnumerateObject()
                    .Where(property => property.Name is not ("traceId" or "instance"))
                    .ToDictionary(property => property.Name, property => property.Value));
        }
    }

    [Fact]
    public async Task TheLookupShowsTheDocumentAndTheAccount()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        using var support = await SendAsync(marked.Biller, HttpMethod.Post, $"{ProjectsUrl()}/{marked.ProjectId}/support/charge");
        var otherCharge = await JsonOfAsync(support, HttpStatusCode.Created);
        var token = await SendTokenAsync(marked, marked.Charge, email);

        using var response = await LookupAsync(factory, token);

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var page = await JsonOfAsync(response);
        Assert.Equal("Open", page.GetProperty("state").GetString());
        Assert.Equal("Projects API Tests", page.GetProperty("tenantName").GetString());
        var document = page.GetProperty("preInvoice");
        Assert.Equal("Anticipo", document.GetProperty("concept").GetString());
        Assert.Equal(4_570_000m, document.GetProperty("totals").GetProperty("total").GetDecimal());
        Assert.Equal("100-USD", page.GetProperty("billingAccount").GetProperty("accountNumber").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("response").ValueKind);
        var regional = page.GetProperty("regional");
        Assert.Equal("America/Bogota", regional.GetProperty("timeZone").GetString());
        Assert.Equal("yyyy-MM-dd", regional.GetProperty("dateFormat").GetString());
        Assert.False(string.IsNullOrEmpty(regional.GetProperty("numberFormat").GetString()));
        var body = await BodyAsync(response);
        Assert.DoesNotContain(otherCharge.GetProperty("concept").GetString()!, body, StringComparison.Ordinal);
        foreach (var figure in new[] { "total", "base", "taxAmount" })
        {
            Assert.DoesNotContain(otherCharge.GetProperty(figure).GetRawText(), body, StringComparison.Ordinal);
        }

        foreach (var forbidden in new[] { "hourlyRate", "memberName", "received", "applied", "balance", "allowedActions", "version", "\"id\"" })
        {
            Assert.DoesNotContain(forbidden, body, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotMatch(AnyId(), body);
    }

    [Fact]
    public async Task AcceptingShowsInTheCharge()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);

        var page = await PageAsync(await AcceptAsync(factory, token));

        Assert.Equal("Accepted", page.GetProperty("state").GetString());
        Assert.NotEqual(default, page.GetProperty("response").GetProperty("respondedAt").GetDateTimeOffset());
        var charge = await ReadChargeAsync(marked);
        Assert.Equal("Accepted", StatusOf(charge));
        Assert.Equal("Client", PreInvoiceOf(charge).GetProperty("respondedBy").GetString());
        Assert.Contains("Invoice", Actions(charge));
        Assert.Equal(1, await CountSystemResponsesAsync(factory));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, Responded));
    }

    [Fact]
    public async Task AskingForChangesKeepsTheComment()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);

        var page = await PageAsync(await ChangesAsync(factory, token, "  Falta la orden de compra  "));

        Assert.Equal("ChangesRequested", page.GetProperty("state").GetString());
        Assert.Equal("Falta la orden de compra", page.GetProperty("response").GetProperty("comment").GetString());
        var charge = await ReadChargeAsync(marked);
        Assert.Equal("Falta la orden de compra", PreInvoiceOf(charge).GetProperty("comment").GetString());
        Assert.Equal("Client", PreInvoiceOf(charge).GetProperty("respondedBy").GetString());
        Assert.Contains("GeneratePreInvoice", Actions(charge));
    }

    [Fact]
    public async Task AnsweringTwiceIs409()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);
        await PageAsync(await AcceptAsync(factory, token));

        Assert.Equal("projects.pre_invoice.closed", await CodeAsync(await AcceptAsync(factory, token), HttpStatusCode.Conflict));
        Assert.Equal("projects.pre_invoice.closed", await CodeAsync(await ChangesAsync(factory, token), HttpStatusCode.Conflict));
        Assert.Equal("Accepted", (await PageAsync(await LookupAsync(factory, token))).GetProperty("state").GetString());

        using var invoiced = await SendAsync(
            marked.Biller, HttpMethod.Put, $"{ChargeUrl(marked.ProjectId, marked.ChargeId)}/invoice",
            new { number = "FV-1024", issuedOn = "2026-12-20" }, ifMatch: IfMatch(VersionOf(await ReadChargeAsync(marked))));
        Assert.Equal(HttpStatusCode.OK, invoiced.StatusCode);

        Assert.Equal("Accepted", (await PageAsync(await LookupAsync(factory, token))).GetProperty("state").GetString());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, Responded));
    }

    [Fact]
    public async Task WhatTheTeamClosedIs409()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);

        async Task AssertClosedAsync(string token)
        {
            foreach (var response in new[]
                     {
                         await LookupAsync(factory, token), await AcceptAsync(factory, token), await ChangesAsync(factory, token),
                     })
            {
                Assert.Equal("projects.pre_invoice.closed", await CodeAsync(response, HttpStatusCode.Conflict));
            }
        }

        // Anulada la prefactura.
        var voided = await SendTokenAsync(marked, marked.Charge, email);
        using var voiding = await VoidPreInvoiceAsync(marked, await ReadChargeAsync(marked));
        Assert.Equal(HttpStatusCode.OK, voiding.StatusCode);
        await AssertClosedAsync(voided);

        // Respondida a mano por alguien del equipo.
        var generated = await PostOnChargeAsync(marked, "pre-invoice", null, VersionOf(await ReadChargeAsync(marked)));
        var answered = await SendTokenAsync(marked, generated, email);
        await PostOnChargeAsync(
            marked, "pre-invoice/respond", new { answer = "ChangesRequested", comment = "Se habló por teléfono" },
            VersionOf(await ReadChargeAsync(marked)));
        await AssertClosedAsync(answered);

        // Anulado el cobro.
        var again = await PostOnChargeAsync(marked, "pre-invoice", null, VersionOf(await ReadChargeAsync(marked)));
        var live = await SendTokenAsync(marked, again, email);
        using var charge = await VoidChargeAsync(
            marked.Biller, marked.ProjectId, marked.ChargeId, Reason, IfMatch(VersionOf(await ReadChargeAsync(marked))));
        Assert.Equal(HttpStatusCode.OK, charge.StatusCode);
        await AssertClosedAsync(live);
        await AssertClosedAsync(voided);
        Assert.Equal(0, await CountSystemResponsesAsync(factory));
    }

    [Fact]
    public async Task EveryUnknownLinkIsTheSame404()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        using var marked = await MarkAdvanceAsync(factory);
        var replaced = await SendTokenAsync(marked, marked.Charge, email);
        var current = await SendTokenAsync(marked, await ReadChargeAsync(marked), email);
        var bodies = new Dictionary<string, string>();

        async Task CollectAsync(string cause, string? token, string slug = Slug)
        {
            bodies[$"{cause}: lookup"] = await NotFoundBodyAsync(await PostAsync(factory, "lookup", new { token }, slug));
            bodies[$"{cause}: accept"] = await NotFoundBodyAsync(await PostAsync(factory, "accept", new { token }, slug));
            bodies[$"{cause}: changes"] = await NotFoundBodyAsync(
                await PostAsync(factory, "request-changes", new { token, comment = "Ajustar" }, slug));
        }

        await CollectAsync("replaced", replaced);
        await CollectAsync("own token, another tenant's slug", current, "projects-api-ff");
        await CollectAsync("invented", new string('z', 43));
        await CollectAsync("malformed", "abc");
        await CollectAsync("null", null);
        await CollectAsync("unknown slug", current, "no-existe-esta-empresa");

        // El mismo token, ahora de una fila de otra empresa: la búsqueda filtra por la del slug.
        await ExecuteSqlAsync(
            factory, $"UPDATE projects.project_pre_invoice_links SET tenant_id = '{OtherTenantId}' WHERE tenant_id = '{TenantId}'");
        await CollectAsync("another tenant's link", current);
        await ExecuteSqlAsync(
            factory, $"UPDATE projects.project_pre_invoice_links SET tenant_id = '{TenantId}' WHERE tenant_id = '{OtherTenantId}'");

        await ExecuteSqlAsync(factory, $"UPDATE tenancy.tenants SET status = 'Suspended' WHERE id = '{TenantId}'");
        await CollectAsync("suspended tenant", current);
        await ExecuteSqlAsync(factory, $"UPDATE tenancy.tenants SET status = 'Active' WHERE id = '{TenantId}'");

        await ExecuteSqlAsync(
            factory, $"UPDATE tenancy.tenant_modules SET status = 'inactive' WHERE tenant_id = '{TenantId}' AND module_key = 'projects'");
        await CollectAsync("tenant without projects", current);
        await ExecuteSqlAsync(
            factory, $"UPDATE tenancy.tenant_modules SET status = 'active' WHERE tenant_id = '{TenantId}' AND module_key = 'projects'");

        var expected = bodies["invented: lookup"];
        Assert.Contains("projects.pre_invoice.not_found", expected, StringComparison.Ordinal);
        Assert.All(bodies, entry => Assert.Equal(expected, entry.Value));
        Assert.Equal("Open", (await PageAsync(await LookupAsync(factory, current))).GetProperty("state").GetString());
        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, Responded));
    }

    [Fact]
    public async Task ACommentIsRequiredToAskForChanges()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);

        using var response = await ChangesAsync(factory, token, "   ");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["comment"], errors.Keys);
        Assert.Equal("Sent", StatusOf(await ReadChargeAsync(marked)));
        Assert.Equal("Open", (await PageAsync(await LookupAsync(factory, token))).GetProperty("state").GetString());
    }

    [Fact]
    public async Task TwoAnswersAtOnceLeaveOne()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);

        var responses = await Task.WhenAll(AcceptAsync(factory, token), ChangesAsync(factory, token));

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.OK, HttpStatusCode.Conflict], responses);
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, Responded));
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task TheCustomerAgainstTheTeamLeavesOne()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);
        var charge = await ReadChargeAsync(marked);

        var customer = AcceptAsync(factory, token);
        var team = VoidPreInvoiceAsync(marked, charge);
        using var accepted = await customer;
        using var voided = await team;

        var outcome = (accepted.StatusCode, voided.StatusCode);
        Assert.True(
            outcome is (HttpStatusCode.OK, HttpStatusCode.PreconditionFailed) or (HttpStatusCode.Conflict, HttpStatusCode.OK),
            $"{outcome} {await BodyAsync(accepted)} {await BodyAsync(voided)}");
        Assert.Equal(accepted.StatusCode == HttpStatusCode.OK ? "Accepted" : "Voided", StatusOf(await ReadChargeAsync(marked)));
    }

    /// <summary>Antes de guardar, sube por SQL la versión del cobro, las veces que se le pida: el choque que ve EF es el real de
    /// Postgres. O deja que otra petición entera escriba primero (<see cref="Before"/>).</summary>
    private sealed class Collisions
    {
        private int _pending;
        private Func<Task>? _before;

        public void Arm(int times) => Volatile.Write(ref _pending, times);

        /// <summary>Corre <paramref name="other"/> justo antes del próximo guardado, una sola vez.</summary>
        public void Before(Func<Task> other) => Volatile.Write(ref _before, other);

        public async Task CollideAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            // Se suelta antes de llamarla: esa petición también guarda por aquí.
            if (Interlocked.Exchange(ref _before, null) is { } other)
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
            await using var command = new NpgsqlCommand(
                $"UPDATE projects.project_charges SET version = version + 1 WHERE tenant_id = '{TenantId}'", connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private sealed class CollidingUnitOfWork(IProjectsUnitOfWork inner, Collisions collisions, IServiceProvider services)
        : IProjectsUnitOfWork
    {
        public async Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            await collisions.CollideAsync(services, cancellationToken);
            await inner.SaveChangesAsync(cancellationToken);
        }

        public void DiscardPendingChanges() => inner.DiscardPendingChanges();

        public Task<IProjectsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            inner.BeginTransactionAsync(cancellationToken);

        public Task LockChargeInvoicingAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
            inner.LockChargeInvoicingAsync(tenantId, chargeId, cancellationToken);

        public Task LockHoursAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
            inner.LockHoursAsync(tenantId, projectId, cancellationToken);

        public Task<ProjectStatus?> HoldStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
            inner.HoldStatusAsync(tenantId, projectId, cancellationToken);

        public Task LockStatusAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
            inner.LockStatusAsync(tenantId, projectId, cancellationToken);
    }

    private static Action<IServiceCollection> Colliding(Collisions collisions) => services =>
    {
        var real = services.Single(service => service.ServiceType == typeof(IProjectsUnitOfWork)).ImplementationType!;
        services.RemoveAll<IProjectsUnitOfWork>();
        services.AddScoped<IProjectsUnitOfWork>(provider => new CollidingUnitOfWork(
            (IProjectsUnitOfWork)ActivatorUtilities.CreateInstance(provider, real), collisions, provider));
    };

    [Fact]
    public async Task AConflictThatLeavesTheLinkOpenIsRetried()
    {
        var collisions = new Collisions();
        var (database, factory, email) = await OpenPageAsync(Colliding(collisions));
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);

        collisions.Arm(3);
        Assert.Equal("concurrency.conflict", await CodeAsync(await AcceptAsync(factory, token), HttpStatusCode.PreconditionFailed));
        Assert.Equal("Sent", StatusOf(await ReadChargeAsync(marked)));
        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, Responded));

        // Dos choques seguidos todavía caben: el tercer intento guarda.
        collisions.Arm(2);
        var page = await PageAsync(await AcceptAsync(factory, token));

        Assert.Equal("Accepted", page.GetProperty("state").GetString());
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, Responded));
    }

    [Fact]
    public async Task AConflictThatClosedTheLinkIs409()
    {
        var collisions = new Collisions();
        var (database, factory, email) = await OpenPageAsync(Colliding(collisions));
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);
        var charge = await ReadChargeAsync(marked);

        // El equipo anula la prefactura entre lo que leyó la respuesta del cliente y su guardado.
        collisions.Before(async () =>
        {
            using var voided = await VoidPreInvoiceAsync(marked, charge);
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        });

        Assert.Equal("projects.pre_invoice.closed", await CodeAsync(await AcceptAsync(factory, token), HttpStatusCode.Conflict));
        Assert.Equal("Voided", StatusOf(await ReadChargeAsync(marked)));
        Assert.Equal(0, await CountAuditEntriesByActionAsync(factory, Responded));
    }

    [Fact]
    public async Task AnsweringWhileTheEmailIsStillGoingOutCounts()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var inside = email.Hold(CustomerEmail);
        var sending = PostSendAsync(marked, marked.Charge);
        await inside.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var page = await PageAsync(await AcceptAsync(factory, TokenOf(email.Attempts.Last())));
        email.Release(CustomerEmail);
        using var sent = await sending;

        Assert.Equal("Accepted", page.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var charge = await ReadChargeAsync(marked);
        Assert.Equal("Accepted", StatusOf(charge));
        Assert.Equal("Client", PreInvoiceOf(charge).GetProperty("respondedBy").GetString());
    }

    [Fact]
    public async Task TheLimiterAnswers429PerIp()
    {
        var (database, factory, _) = await OpenPageAsync();
        await using var __ = database;
        using var ___ = factory;
        const string nobody = "no-existe-esta-empresa";
        var token = new string('z', 43);
        using var visitor = PublicClient(factory);
        using var other = PublicClient(factory);
        Task<HttpResponseMessage> Send(HttpClient client, string route) =>
            PostAsync(factory, route, new { token, comment = "Ajustar" }, nobody, client);

        async Task AssertLimitedAsync(string route)
        {
            using var limited = await Send(visitor, route);
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.NotNull(limited.Headers.RetryAfter);
            Assert.Equal("no-store", limited.Headers.CacheControl?.ToString());
            using var allowed = await Send(other, route);
            Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        }

        for (var attempt = 0; attempt < 30; attempt++)
        {
            using var allowed = await Send(visitor, "lookup");
            Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        }

        await AssertLimitedAsync("lookup");

        // Aceptar y pedir cambios comparten el cupo: seis y cuatro, y el undécimo ya no pasa.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var allowed = await Send(visitor, attempt < 6 ? "accept" : "request-changes");
            Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        }

        await AssertLimitedAsync("request-changes");
    }

    // La página no lee la sesión ni la cookie y la defensa CSRF sigue puesta: con la autenticación real, sin sesión es 200 y sin
    // X-Qep-Client es 403.
    [Fact]
    public async Task ThePageNeedsNoSessionButKeepsTheCsrfDefense()
    {
        var (database, factory, email) = await OpenPageAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var token = await SendTokenAsync(marked, marked.Charge, email);
        using var realAuth = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:UseDevelopmentStub", "false");
            builder.UseSetting("Authentication:Audience", "qep-projects-public-tests");
        });
        using var client = PublicClient(realAuth);
        using var withoutHeader = PublicClient(realAuth, clientHeader: false);
        using var withCookie = new HttpRequestMessage(HttpMethod.Post, PublicUrl(Slug, "lookup"))
        {
            Content = JsonContent.Create(new { token }),
        };
        withCookie.Headers.Add("Cookie", "qep_session=una-sesion-de-otra-empresa");

        using var plain = await PostAsync(realAuth, "lookup", new { token }, client: client);
        using var cookie = await client.SendAsync(withCookie, Ct);
        using var forbidden = await PostAsync(realAuth, "accept", new { token }, client: withoutHeader);

        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal(HttpStatusCode.OK, cookie.StatusCode);
        Assert.Equal(await BodyAsync(plain), await BodyAsync(cookie));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Contains("X-Qep-Client", await BodyAsync(forbidden), StringComparison.Ordinal);
    }

    // CA-6: con todo el log en Trace y capturado, tras consultar, fallar y responder, ni el token ni el comentario aparecen fuera de donde van.
    [Fact]
    public async Task TheTokenIsNowhereAfterAnswering()
    {
        const string comment = "Comentario privado del cliente";
        var logs = new CapturingLoggerProvider();
        var (database, factory, email) = await OpenPageAsync(
            services => services.AddSingleton<ILoggerProvider>(logs),
            builder =>
            {
                builder.UseSetting("Logging:LogLevel:Default", "Trace");
                builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
            });
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var replaced = await SendTokenAsync(marked, marked.Charge, email);
        var token = await SendTokenAsync(marked, await ReadChargeAsync(marked), email);
        var responses = new[]
        {
            await LookupAsync(factory, token),
            await ChangesAsync(factory, token, new string('a', 501)),
            await ChangesAsync(factory, token, comment),
            await AcceptAsync(factory, token),
            await LookupAsync(factory, replaced),
        };
        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity, HttpStatusCode.OK, HttpStatusCode.Conflict, HttpStatusCode.NotFound],
            responses.Select(response => response.StatusCode));

        // Los cuerpos de error no repiten el token; las respuestas 200 traen el comentario y es lo que la página muestra.
        var bodies = new List<string>();
        foreach (var response in responses)
        {
            bodies.Add(await BodyAsync(response));
            response.Dispose();
        }

        Assert.NotEmpty(logs.Entries);
        var rows = new Dictionary<string, IReadOnlyList<string>>
        {
            ["outbox"] = await TextsAsync(factory, "SELECT m::text FROM platform.outbox_messages m"),
            ["audit"] = await TextsAsync(factory, "SELECT e::text FROM audit.entries e"),
            ["failures"] = await TextsAsync(factory, "SELECT f::text FROM platform.request_failures f"),
            ["charge"] = await TextsAsync(factory, "SELECT c::text FROM projects.project_charges c"),
            ["preInvoice"] = await TextsAsync(factory, "SELECT p::text FROM projects.project_pre_invoices p"),
            ["link"] = await TextsAsync(factory, "SELECT l::text FROM projects.project_pre_invoice_links l"),
        };
        Assert.NotEmpty(rows["audit"]);
        Assert.NotEmpty(rows["link"]);
        foreach (var secret in new[] { token, replaced })
        {
            Assert.DoesNotContain(logs.Entries, entry => entry.Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(bodies, body => body.Contains(secret, StringComparison.Ordinal));
            Assert.All(rows.Values, table => Assert.DoesNotContain(table, row => row.Contains(secret, StringComparison.Ordinal)));
        }

        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(comment, StringComparison.Ordinal));
        Assert.All(
            new[] { rows["audit"], rows["outbox"], rows["failures"] },
            table => Assert.DoesNotContain(table, row => row.Contains(comment, StringComparison.Ordinal)));
    }
}
