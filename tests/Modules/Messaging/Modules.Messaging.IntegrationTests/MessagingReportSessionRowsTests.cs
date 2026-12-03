using System.Globalization;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using Modules.Messaging.Infrastructure.Persistence;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;
using static Modules.Messaging.IntegrationTests.MessagingReportApiTests;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-03 (rendimiento de <c>/reports/summary</c>), T-1: las filas que devuelve <see cref="IMessagingReportSource.LoadAsync"/> en los
/// bordes que una reescritura de la consulta de sesiones trata distinto por dentro. Caracterizan el comportamiento que ya existía: se escribieron
/// en verde sobre la consulta de cinco <c>LATERAL</c> por sesión, antes de tocarla. Las del API miden agregados; éstas, cada sesión.
/// </summary>
public sealed class MessagingReportSessionRowsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);

    /// <summary>Del 5 al 11 de octubre de 2026 en Bogotá, como el escenario del API.</summary>
    private static readonly ReportWindow Week = new(
        new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 11),
        new DateTimeOffset(2026, 10, 5, 5, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 12, 5, 0, 0, TimeSpan.Zero));

    private static string At(DateTimeOffset? value) =>
        value is { } at ? at.ToOffset(Bogota).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) : "-";

    /// <summary>Cada sesión como <c>conversación|arranque|entrante|primera respuesta|respuesta humana@miembro|primer entrante</c>.</summary>
    private static string[] Rows(IEnumerable<ReportSessionRow> sessions, Dictionary<Guid, string> names, Guid laura) =>
        [.. sessions
            .Select(s => string.Join('|',
                names[s.ConversationId], At(s.SessionStart), At(s.StartInboundAt), At(s.FirstAnyOutboundAt),
                At(s.FirstMemberOutboundAt) + "@" + (s.FirstMemberId is null ? "-" : s.FirstMemberId == laura ? "laura" : "otro"),
                At(s.FirstInboundEverAt)))
            .Order(StringComparer.Ordinal)];

    [Fact]
    public async Task SessionRowsKeepTheirBoundariesAtTheEdges()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var campaign = await CampaignAsync(f, laura);

        // a: dos Reopened en el mismo instante, y el entrante con el mismo created_at que su Reopened (H-3): dos sesiones iguales.
        var a = await ConversationAsync(f, "573000000101", Bog(10, 5, 9));
        await InboundAsync(f, a, Bog(10, 5, 9));
        await MessageAsync(f, a, Bog(10, 5, 9, 1), 2, member: laura);
        await ReopenedAsync(f, a, Bog(10, 6, 9));
        await ReopenedAsync(f, a, Bog(10, 6, 9));
        await InboundAsync(f, a, Bog(10, 6, 9));
        await MessageAsync(f, a, Bog(10, 6, 9, 2), 2, member: laura);

        // b: un Reopened en el mismo instante que la creación: la sesión de la creación no termina en él (el fin es estrictamente después).
        var b = await ConversationAsync(f, "573000000102", Bog(10, 5, 10));
        await ReopenedAsync(f, b, Bog(10, 5, 10));
        await InboundAsync(f, b, Bog(10, 5, 10));
        await MessageAsync(f, b, Bog(10, 5, 10, 3), 2, member: laura);

        // d: la abre un asesor y el contacto no escribe (S3): sesión sin reloj.
        var d = await ConversationAsync(f, "573000000104", Bog(10, 6, 8));
        await MessageAsync(f, d, Bog(10, 6, 8), 2, member: laura);

        // e: arranca el último día del periodo y termina después: la respuesta del 12 (fuera de la ventana) es suya; la del 13, ya no.
        var e = await ConversationAsync(f, "573000000105", Bog(10, 11, 20));
        await InboundAsync(f, e, Bog(10, 11, 20));
        await MessageAsync(f, e, Bog(10, 12, 9), 2, sentByKind: 2);
        await ReopenedAsync(f, e, Bog(10, 13, 9));
        await MessageAsync(f, e, Bog(10, 13, 9, 30), 2, member: laura);

        // f: importada (rama 3). El historial no es actividad; un saliente en vivo antes del primer entrante no es respuesta; el primer
        // entrante de la conversación es el importado, con su occurred_at (dos días antes de su created_at).
        var fConversation = await ConversationAsync(f, "573000000106", Bog(9, 1, 9));
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.conversations SET imported = true WHERE id = @id", ("id", fConversation));
        await MarkImportedAsync(f, await MessageAsync(f, fConversation, Bog(9, 1, 9), 1));
        await MarkImportedAsync(f, await MessageAsync(f, fConversation, Bog(9, 1, 9, 1), 2, member: laura));
        await MessageAsync(f, fConversation, Bog(10, 7, 8), 2, member: laura);
        await InboundAsync(f, fConversation, Bog(10, 7, 9));
        await MessageAsync(f, fConversation, Bog(10, 7, 9, 4), 2, member: laura);

        // g: la abre una campaña (rama 4); una respuesta antes del primer entrante no cuenta, la de después sí.
        var g = await ConversationAsync(f, "573000000107", Bog(10, 5, 8));
        await RecipientAsync(f, campaign, g, await MessageAsync(f, g, Bog(10, 5, 8), 2, kind: 11, member: laura));
        await MessageAsync(f, g, Bog(10, 6, 9), 2, member: laura);
        await InboundAsync(f, g, Bog(10, 8, 9));
        await MessageAsync(f, g, Bog(10, 8, 9, 6), 2, member: laura);

        // h: dato raro, un Reopened anterior a la creación. Las dos sesiones terminan igual (ninguna tiene un Reopened después).
        var h = await ConversationAsync(f, "573000000108", Bog(10, 6, 12));
        await ReopenedAsync(f, h, Bog(10, 6, 11));
        await InboundAsync(f, h, Bog(10, 6, 12));
        await MessageAsync(f, h, Bog(10, 6, 12, 5), 2, member: laura);

        // i: Instagram, respondida por un eco (sin autor): primera respuesta, nunca humana.
        var i = await ConversationAsync(f, "17841400000000109", Bog(10, 9, 9), instagram: true);
        await InboundAsync(f, i, Bog(10, 9, 9), instagram: true);
        await MessageAsync(f, i, Bog(10, 9, 9, 3), 2, instagram: true);

        var names = new Dictionary<Guid, string> { [a] = "a", [b] = "b", [d] = "d", [e] = "e", [fConversation] = "f", [g] = "g", [h] = "h", [i] = "i" };

        using var scope = f.Factory.Services.CreateScope();
        var source = scope.ServiceProvider.GetRequiredService<IMessagingReportSource>();
        var all = await source.LoadAsync(f.Tenant.TenantId, Week, null, Week.EndExclusiveUtc, Ct);

        Assert.Equal(
            [
                "a|10-05 09:00|10-05 09:00|10-05 09:01|10-05 09:01@laura|10-05 09:00",
                "a|10-06 09:00|10-06 09:00|10-06 09:02|10-06 09:02@laura|10-05 09:00",
                "a|10-06 09:00|10-06 09:00|10-06 09:02|10-06 09:02@laura|10-05 09:00",
                "b|10-05 10:00|10-05 10:00|10-05 10:03|10-05 10:03@laura|10-05 10:00",
                "b|10-05 10:00|10-05 10:00|10-05 10:03|10-05 10:03@laura|10-05 10:00",
                "d|10-06 08:00|-|-|-@-|-",
                "e|10-11 20:00|10-11 20:00|10-12 09:00|-@-|10-11 20:00",
                "f|10-07 09:00|10-07 09:00|10-07 09:04|10-07 09:04@laura|08-30 09:00",
                "g|10-08 09:00|10-08 09:00|10-08 09:06|10-08 09:06@laura|10-08 09:00",
                "h|10-06 11:00|10-06 12:00|10-06 12:05|10-06 12:05@laura|10-06 12:00",
                "h|10-06 12:00|10-06 12:00|10-06 12:05|10-06 12:05@laura|10-06 12:00",
                "i|10-09 09:00|10-09 09:00|10-09 09:03|-@-|10-09 09:00",
            ],
            Rows(all.Sessions, names, laura));
        Assert.Equal(["a", "b", "e", "g", "h", "i"], all.NewContacts.Select(n => names[n.ConversationId]).Order(StringComparer.Ordinal));

        var instagram = await source.LoadAsync(f.Tenant.TenantId, Week, ConversationChannel.Instagram, Week.EndExclusiveUtc, Ct);
        Assert.Equal(["i|10-09 09:00|10-09 09:00|10-09 09:03|-@-|10-09 09:00"], Rows(instagram.Sessions, names, laura));
        Assert.Equal(["i"], instagram.NewContacts.Select(n => names[n.ConversationId]));
    }

    /// <summary>
    /// Spec 2026-12-03 D-4 y D-5: las consultas del reporte corren en una transacción de solo lectura sin JIT (compilar costaba ~3,7 s por
    /// consulta) y con su propio tiempo de espera; fuera de ella, el <c>DbContext</c> vuelve a como estaba.
    /// </summary>
    [Fact]
    public async Task TheReportQueriesRunReadOnlyWithoutJitAndWithTheirOwnTimeout()
    {
        await using var lease = await RentAsync();
        var factory = FactoryFor(lease.Database.GetConnectionString());
        using var scope = factory.Services.CreateScope();
        var source = (MessagingReportSource)scope.ServiceProvider.GetRequiredService<IMessagingReportSource>();
        var database = scope.ServiceProvider.GetRequiredService<MessagingDbContext>().Database;
        var before = database.GetCommandTimeout();

        var inside = await source.ReadAsync(async token => (
            Jit: await database.SqlQuery<string>($"SELECT current_setting('jit') AS \"Value\"").SingleAsync(token),
            ReadOnly: await database.SqlQuery<string>($"SELECT current_setting('transaction_read_only') AS \"Value\"").SingleAsync(token),
            Timeout: database.GetCommandTimeout()), Ct);

        Assert.Equal(("off", "on", (int?)MessagingReportSource.CommandTimeoutSeconds), inside);
        Assert.Equal(before, database.GetCommandTimeout());
        Assert.Equal("on", await database.SqlQuery<string>($"SELECT current_setting('jit') AS \"Value\"").SingleAsync(Ct));
    }

    /// <summary>
    /// Spec 2026-12-03 E-3 y F-2: cada sentencia del reporte tiene 45 s en el servidor; al vencer es 422 en <c>from</c>, como la búsqueda de
    /// mensajes, y no 500. El tope no sale de la transacción del reporte.
    /// </summary>
    [Fact]
    public async Task AReportQueryThatHitsTheStatementTimeoutIsAValidationErrorOnFrom()
    {
        await using var lease = await RentAsync();
        var factory = FactoryFor(lease.Database.GetConnectionString());
        using var scope = factory.Services.CreateScope();
        var source = (MessagingReportSource)scope.ServiceProvider.GetRequiredService<IMessagingReportSource>();
        var database = scope.ServiceProvider.GetRequiredService<MessagingDbContext>().Database;
        Task<string> TimeoutAsync(CancellationToken token) =>
            database.SqlQuery<string>($"SELECT current_setting('statement_timeout') AS \"Value\"").SingleAsync(token);
        var outside = await TimeoutAsync(Ct);

        // El mismo camino con el tope bajado dentro de la transacción, para no esperar 45 s.
        var exception = await Assert.ThrowsAsync<ValidationException>(() => source.ReadAsync(async token =>
        {
            await database.ExecuteSqlRawAsync("SET LOCAL statement_timeout = '50ms'", token);
            return await database.ExecuteSqlRawAsync("SELECT pg_sleep(10)", token);
        }, Ct));

        var failure = Assert.Single(exception.Errors);
        Assert.Equal("from", failure.PropertyName);
        Assert.Equal("El reporte tardó demasiado. Elige un rango de fechas más corto e intenta de nuevo.", failure.ErrorMessage);
        Assert.Equal(outside, await TimeoutAsync(Ct));
        Assert.Equal("45s", await source.ReadAsync(TimeoutAsync, Ct));
    }

    /// <summary>Que el cliente cierre la petición también cancela la consulta en Postgres (<c>57014</c>), pero no es un rango muy amplio.</summary>
    [Fact]
    public async Task ACancelledReportRequestIsNotAValidationError()
    {
        await using var lease = await RentAsync();
        var factory = FactoryFor(lease.Database.GetConnectionString());
        using var scope = factory.Services.CreateScope();
        var source = (MessagingReportSource)scope.ServiceProvider.GetRequiredService<IMessagingReportSource>();
        var database = scope.ServiceProvider.GetRequiredService<MessagingDbContext>().Database;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.ReadAsync(
            token => database.ExecuteSqlRawAsync("SELECT pg_sleep(10)", token), cancellation.Token));
    }
}
