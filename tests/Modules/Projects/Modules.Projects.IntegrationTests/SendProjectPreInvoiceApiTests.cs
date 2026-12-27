using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Notifications.Application;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Projects.IntegrationTests.ProjectBillingApiTests;
using static Modules.Projects.IntegrationTests.ProjectChargesApiTests;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>El envío de la prefactura al cliente por HTTP contra Postgres y el canal de correo doble (spec 2026-12-23, tarjeta 659), sobre el
/// proyecto de precio fijo de la siembra. El cliente es <c>compras@verde.co</c>.</summary>
public sealed partial class SendProjectPreInvoiceApiTests
{
    internal const string CustomerEmail = "compras@verde.co";
    private const string Note = "Quedamos atentos a tu confirmación";
    private const string Sent = "projects.pre_invoice.sent";
    private const string Resent = "projects.pre_invoice.resent";
    private const string SendFailed = "projects.pre_invoice.send_failed";

    [GeneratedRegex(@"/prefactura/projects-api-tests#token=([A-Za-z0-9_-]{43})(?![A-Za-z0-9_-])")]
    private static partial Regex TokenInLink();

    private static string SettingsUrl(Guid projectId) => $"{ProjectsUrl()}/{projectId}/billing/settings";

    internal static string ChargeUrl(Guid projectId, Guid chargeId) => $"{ProjectsUrl()}/{projectId}/charges/{chargeId}";

    private static string SendUrl(Guid projectId, Guid chargeId) => $"{ChargeUrl(projectId, chargeId)}/pre-invoice/send";

    internal static string IfMatch(long version) => $"\"{version}\"";

    internal static Guid IdOf(JsonElement charge) => charge.GetProperty("id").GetGuid();

    internal static long VersionOf(JsonElement charge) => charge.GetProperty("version").GetInt64();

    internal static JsonElement PreInvoiceOf(JsonElement charge) => charge.GetProperty("preInvoice");

    internal static string? StatusOf(JsonElement charge) => PreInvoiceOf(charge).GetProperty("status").GetString();

    internal static IEnumerable<string?> Actions(JsonElement charge) =>
        charge.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString());

    internal static async Task<(PostgreSqlContainer Database, QepApiFactory Factory, RecordingEmailChannel Email)> OpenWithChannelAsync(
        bool publicPage = true, Action<IServiceCollection>? services = null, Action<IWebHostBuilder>? host = null)
    {
        var email = new RecordingEmailChannel();
        var (database, factory) = await OpenAsync(
            configureServices: collection =>
            {
                collection.RemoveAll<IEmailChannel>();
                collection.AddSingleton<IEmailChannel>(email);
                services?.Invoke(collection);
            },
            configureHost: builder =>
            {
                if (publicPage)
                {
                    builder.UseSetting("Projects:PreInvoices:PublicLinks", "true");
                }

                host?.Invoke(builder);
            });
        return (database, factory, email);
    }

    internal sealed record Marked(Setup Setup, Guid ProjectId, HttpClient Biller, JsonElement Charge) : IDisposable
    {
        public Guid ChargeId => IdOf(Charge);

        public void Dispose()
        {
            Biller.Dispose();
            Setup.Dispose();
        }
    }

    /// <summary>El anticipo marcado con la opción activa; <paramref name="withAccount"/> en falso deja la prefactura sin cuenta.</summary>
    internal static async Task<Marked> MarkAdvanceAsync(QepApiFactory factory, bool withAccount = true)
    {
        var setup = await SetUpApprovedWithBillingAsync(factory, ProjectBillingMode.Fixed);
        if (!withAccount)
        {
            await ExecuteSqlAsync(
                factory,
                $"UPDATE quotations.quotations SET billing_bank_name = NULL, billing_account_number = NULL WHERE id = '{setup.Quotation.Id}'");
        }

        var projectId = await CreateProjectAsync(factory, setup);
        var biller = CreateBiller(factory, setup);
        await ProjectPreInvoicesApiTests.EnableAsync(biller, projectId);
        return new Marked(setup, projectId, biller, await ChargeAsync(biller, projectId, AdvanceMilestone));
    }

    internal static Task<HttpResponseMessage> PostSendAsync(
        HttpClient client, Guid projectId, Guid chargeId, long version, string? note = null) =>
        SendAsync(client, HttpMethod.Post, SendUrl(projectId, chargeId), new { note }, ifMatch: IfMatch(version));

    internal static Task<HttpResponseMessage> PostSendAsync(Marked marked, JsonElement charge, string? note = null) =>
        PostSendAsync(marked.Biller, marked.ProjectId, marked.ChargeId, VersionOf(charge), note);

    internal static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        await OpenedBoard.JsonOfAsync(response, expected);

    internal static async Task<JsonElement> SentAsync(Marked marked, JsonElement charge)
    {
        using var response = await PostSendAsync(marked, charge);
        return await JsonOfAsync(response);
    }

    internal static async Task<JsonElement> ReadChargeAsync(Marked marked) =>
        (await GetBillingAsync(marked.Biller, marked.ProjectId)).GetProperty("charges").EnumerateArray()
            .Single(charge => IdOf(charge) == marked.ChargeId);

    internal static Task<HttpResponseMessage> VoidPreInvoiceAsync(Marked marked, JsonElement charge) =>
        SendAsync(
            marked.Biller, HttpMethod.Post, $"{ChargeUrl(marked.ProjectId, marked.ChargeId)}/pre-invoice/void", Reason,
            ifMatch: IfMatch(VersionOf(charge)));

    internal static string TokenOf(EmailMessage message)
    {
        var match = TokenInLink().Match(message.TextBody);
        Assert.True(match.Success, "The email carries the pre-invoice link.");
        return match.Groups[1].Value;
    }

    /// <summary>Si el enlace de ese token todavía abre, leyendo el cobro por el repositorio.</summary>
    private static async Task<bool> IsOpenAsync(QepApiFactory factory, Marked marked, string token)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var linkId = Assert.Single(await GuidsAsync(
            factory, $"SELECT id FROM projects.project_pre_invoice_links WHERE encode(token_hash, 'hex') = '{hash}'"));
        await using var scope = factory.Services.CreateAsyncScope();
        var charge = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .FindAsync(Guid.Parse(TenantId), marked.ProjectId, marked.ChargeId, TestContext.Current.CancellationToken);
        return charge!.IsPreInvoiceLinkOpen(linkId);
    }

    private static async Task<IReadOnlyList<Guid>> GuidsAsync(QepApiFactory factory, string sql)
    {
        var connectionString = factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()
            .GetSection("ConnectionStrings")["QepDatabase"]!;
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static Task<IReadOnlyList<Guid>> LinkIdsAsync(QepApiFactory factory) =>
        GuidsAsync(factory, "SELECT id FROM projects.project_pre_invoice_links");

    [Fact]
    public async Task SendingEmailsTheCustomer()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);

        using var response = await PostSendAsync(marked, marked.Charge, Note);
        var sent = await JsonOfAsync(response);

        Assert.Equal("Sent", StatusOf(sent));
        var sentAt = PreInvoiceOf(sent).GetProperty("sentAt").GetDateTimeOffset();
        Assert.Equal(VersionOf(marked.Charge) + 2, VersionOf(sent));
        Assert.Equal(["Void", "SendPreInvoice", "RespondPreInvoice", "VoidPreInvoice"], Actions(sent));
        var message = Assert.Single(email.Sent);
        Assert.Equal(CustomerEmail, message.ToAddress);
        Assert.Contains("US$ 4.570.000,00", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("100-USD", message.TextBody, StringComparison.Ordinal);
        Assert.Contains(Note, message.TextBody, StringComparison.Ordinal);
        var token = TokenOf(message);
        Assert.Single(await LinkIdsAsync(factory));
        Assert.True(await IsOpenAsync(factory, marked, token));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, Sent));
        var listed = PreInvoiceOf(await ReadChargeAsync(marked)).GetProperty("sentAt").GetDateTimeOffset();
        // Postgres guarda microsegundos.
        Assert.Equal(sentAt, listed, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task ResendingChangesTheLinkAndClosesTheOldOne()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);

        await SentAsync(marked, await SentAsync(marked, marked.Charge));

        var tokens = email.Sent.Select(TokenOf).ToList();
        Assert.Equal(2, tokens.Distinct().Count());
        Assert.False(await IsOpenAsync(factory, marked, tokens[0]));
        Assert.True(await IsOpenAsync(factory, marked, tokens[1]));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, Resent));
    }

    [Fact]
    public async Task WithoutThePublicPageTheEmailHasNoLink()
    {
        var (database, factory, email) = await OpenWithChannelAsync(publicPage: false);
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);

        var sent = await SentAsync(marked, marked.Charge);

        Assert.Equal("Sent", StatusOf(sent));
        Assert.DoesNotContain("#token=", Assert.Single(email.Sent).TextBody, StringComparison.Ordinal);
        Assert.Empty(await LinkIdsAsync(factory));
    }

    [Fact]
    public async Task WithoutAnAccountItIsNotSent()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory, withAccount: false);

        using var rejected = await PostSendAsync(marked, marked.Charge);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("projects.pre_invoice.billing_account_required", (await ProblemOfAsync(rejected)).Code);
        Assert.Empty(email.Attempts);
        Assert.Equal(["Void", "RespondPreInvoice", "VoidPreInvoice"], Actions(marked.Charge));
        using var chosen = await SendAsync(
            marked.Biller, HttpMethod.Put, SettingsUrl(marked.ProjectId),
            new
            {
                cutDay = (int?)null,
                billingCompanyId = (Guid?)null,
                billingAccount = new { bankName = "Bancolombia", accountNumber = "100-USD", currency = "USD" },
            },
            ifMatch: IfMatch(1));
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        Assert.Equal("Sent", StatusOf(await SentAsync(marked, await ReadChargeAsync(marked))));
    }

    [Fact]
    public async Task ARejectedEmailLeavesItAsItWas()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        email.FailFor(CustomerEmail);

        using var rejected = await PostSendAsync(marked, marked.Charge);

        Assert.Equal(HttpStatusCode.BadGateway, rejected.StatusCode);
        Assert.Equal("projects.pre_invoice.email_failed", (await ProblemOfAsync(rejected)).Code);
        var charge = await ReadChargeAsync(marked);
        Assert.Equal("Generated", StatusOf(charge));
        Assert.Equal(JsonValueKind.Null, PreInvoiceOf(charge).GetProperty("sentAt").ValueKind);
        Assert.False(await IsOpenAsync(factory, marked, TokenOf(Assert.Single(email.Attempts))));
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, SendFailed));
        email.StopFailing(CustomerEmail);
        Assert.Equal("Sent", StatusOf(await SentAsync(marked, charge)));
    }

    [Fact]
    public async Task ARejectedResendKeepsThePreviousLink()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        await SentAsync(marked, marked.Charge);
        var before = await ReadChargeAsync(marked);
        email.FailFor(CustomerEmail);

        using var rejected = await PostSendAsync(marked, before);

        Assert.Equal(HttpStatusCode.BadGateway, rejected.StatusCode);
        var after = await ReadChargeAsync(marked);
        Assert.Equal("Sent", StatusOf(after));
        Assert.Equal(PreInvoiceOf(before).GetProperty("sentAt").GetRawText(), PreInvoiceOf(after).GetProperty("sentAt").GetRawText());
        Assert.True(await IsOpenAsync(factory, marked, TokenOf(Assert.Single(email.Sent))));
    }

    [Fact]
    public async Task TwoSendsAtOnceSendOneEmail()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var inside = email.Hold(CustomerEmail);
        var first = PostSendAsync(marked, marked.Charge);
        await inside.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        using var stale = await PostSendAsync(marked, marked.Charge);
        var readWhileSending = await ReadChargeAsync(marked);
        using var current = await PostSendAsync(marked, readWhileSending);
        email.Release(CustomerEmail);
        using var sent = await first;
        // Terminar el envío subió la versión: la leída mientras salía el correo ya es vieja.
        using var retried = await PostSendAsync(marked, readWhileSending);

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(stale)).Code);
        Assert.Equal(HttpStatusCode.Conflict, current.StatusCode);
        Assert.Equal("projects.pre_invoice.send_in_progress", (await ProblemOfAsync(current)).Code);
        Assert.Equal(HttpStatusCode.PreconditionFailed, retried.StatusCode);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(retried)).Code);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Single(email.Attempts);
    }

    [Fact]
    public async Task VoidingWhileARejectedEmailIsOutLeavesNoSentDate()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        email.FailFor(CustomerEmail);
        var inside = email.Hold(CustomerEmail);
        var sending = PostSendAsync(marked, marked.Charge);
        await inside.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        using var voided = await VoidPreInvoiceAsync(marked, await ReadChargeAsync(marked));
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        email.Release(CustomerEmail);
        using var rejected = await sending;

        Assert.Equal(HttpStatusCode.BadGateway, rejected.StatusCode);
        var charge = await ReadChargeAsync(marked);
        Assert.Equal("Voided", StatusOf(charge));
        Assert.Equal(JsonValueKind.Null, PreInvoiceOf(charge).GetProperty("sentAt").ValueKind);
        Assert.Equal(1, await CountAuditEntriesByActionAsync(factory, SendFailed));
    }

    [Fact]
    public async Task VoidingWhileTheEmailGoesOutWins()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        var inside = email.Hold(CustomerEmail);
        var sending = PostSendAsync(marked, marked.Charge);
        await inside.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        using var voided = await VoidPreInvoiceAsync(marked, await ReadChargeAsync(marked));
        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        email.Release(CustomerEmail);
        using var response = await sending;

        Assert.Equal("Voided", StatusOf(await JsonOfAsync(response)));
        Assert.False(await IsOpenAsync(factory, marked, TokenOf(Assert.Single(email.Sent))));
    }

    [Fact]
    public async Task ABlankProjectWritesToItsOwnCustomer()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        var ready = await ProjectChargeDraftsApiTests.ReadyBlankAsync(factory);
        await ProjectChargeDraftsApiTests.PriceTheBlankHourAsync(factory, ready);
        var members = new Members(ready.Worker, ready.Worker, ready.Worker, ready.Worker);
        using var lead = CreateLeadClient(factory, members);
        var customerId = await CreateCustomerAsync(lead);
        await ExecuteSqlAsync(factory, $"UPDATE projects.projects SET customer_id = '{customerId}' WHERE id = '{ready.Project}'");
        await ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO companies.company_bank_accounts (company_id, ordinal, bank_name, account_number, currency)
            VALUES ('{ready.Company}', 1, 'Bancolombia', '100-COP', 'COP')
            """);
        using var client = CreateBillingClient(factory);
        using var saved = await SendAsync(
            client, HttpMethod.Put, SettingsUrl(ready.Project),
            new
            {
                cutDay = (int?)null,
                billingCompanyId = (Guid?)ready.Company,
                billingAccount = new { bankName = "Bancolombia", accountNumber = "100-COP", currency = "COP" },
                preInvoiceEnabled = true,
            },
            ifMatch: IfMatch(1));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var drafted = await ProjectChargeDraftsApiTests.CreateDraftAsync(client, ready.Project);
        var draftId = IdOf((await JsonOfAsync(drafted, HttpStatusCode.Created)).GetProperty("charge"));
        using var confirmed = await SendAsync(
            client, HttpMethod.Post, $"{ChargeUrl(ready.Project, draftId)}/confirm", ifMatch: IfMatch(1));
        var charge = (await JsonOfAsync(confirmed)).GetProperty("charge");

        using var response = await PostSendAsync(client, ready.Project, draftId, VersionOf(charge));

        Assert.Equal("Sent", StatusOf(await JsonOfAsync(response)));
        Assert.Equal(CustomerEmail, Assert.Single(email.Sent).ToAddress);
    }

    [Fact]
    public async Task TheVersionOfTheChargeIsRequired()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);

        using var missing = await SendAsync(
            marked.Biller, HttpMethod.Post, SendUrl(marked.ProjectId, marked.ChargeId), new { note = (string?)null });
        using var stale = await PostSendAsync(marked.Biller, marked.ProjectId, marked.ChargeId, 9);

        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Empty(email.Attempts);
    }

    internal static async Task<IReadOnlyList<string>> TextsAsync(QepApiFactory factory, string sql)
    {
        var connectionString = factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()
            .GetSection("ConnectionStrings")["QepDatabase"]!;
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    // CA-5: el token sólo está en el correo. Con todo el log en Trace y capturado, tras un envío aceptado y uno rechazado ninguno de los dos
    // aparece en un log, en la respuesta, en el outbox, en la auditoría, en los fallos de petición ni en las filas.
    [Fact]
    public async Task TheTokenIsNowhereButInTheEmail()
    {
        var email = new RecordingEmailChannel();
        var logs = new CapturingLoggerProvider();
        var (database, factory) = await OpenAsync(
            configureServices: services =>
            {
                services.RemoveAll<IEmailChannel>();
                services.AddSingleton<IEmailChannel>(email);
                services.AddSingleton<ILoggerProvider>(logs);
            },
            configureHost: builder =>
            {
                builder.UseSetting("Projects:PreInvoices:PublicLinks", "true");
                builder.UseSetting("Logging:LogLevel:Default", "Trace");
                builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
            });
        await using var _ = database;
        using var __ = factory;
        using var marked = await MarkAdvanceAsync(factory);
        using var accepted = await PostSendAsync(marked, marked.Charge, Note);
        var sent = await JsonOfAsync(accepted);
        email.FailFor(CustomerEmail);
        using var rejected = await PostSendAsync(marked, sent, Note);
        Assert.Equal(HttpStatusCode.BadGateway, rejected.StatusCode);
        var tokens = email.Attempts.Select(TokenOf).ToList();
        Assert.Equal(2, tokens.Distinct().Count());

        var texts = new List<string>(logs.Entries) { await BodyAsync(accepted), await BodyAsync(rejected) };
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
        foreach (var token in tokens)
        {
            Assert.DoesNotContain(texts, text => text.Contains(token, StringComparison.Ordinal));
            Assert.All(rows.Values, table => Assert.DoesNotContain(table, row => row.Contains(token, StringComparison.Ordinal)));
        }

        // La nota va en el correo y en ningún otro lado.
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(Note, StringComparison.Ordinal));
        Assert.DoesNotContain(rows["audit"], row => row.Contains(Note, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutThePermissionOrFromAnotherCompanyItIs403()
    {
        var (database, factory, email) = await OpenWithChannelAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        using var marked = await MarkAdvanceAsync(factory);
        var otherProject = await InsertBlankProjectAsync(factory, marked.Setup.Members.Lead.MembershipId);
        var version = VersionOf(marked.Charge);
        using var manager = CreateManager(factory);
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, ProjectsPermissions.BillingManage);

        using var withoutPermission = await PostSendAsync(manager, marked.ProjectId, marked.ChargeId, version);
        using var otherTenant = await PostSendAsync(stranger, marked.ProjectId, marked.ChargeId, version);
        using var notThere = await PostSendAsync(marked.Biller, otherProject, marked.ChargeId, version);

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notThere.StatusCode);
        Assert.Equal("projects.charge.not_found", (await ProblemOfAsync(notThere)).Code);
        Assert.Empty(email.Attempts);
    }
}
