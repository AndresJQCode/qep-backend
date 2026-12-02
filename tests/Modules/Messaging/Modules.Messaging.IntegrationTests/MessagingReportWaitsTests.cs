using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Application;
using Modules.Messaging.Domain;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;
using static Modules.Messaging.IntegrationTests.MessagingReportApiTests;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-02 (esperas) § 3: <see cref="IMessagingReportSource.WaitsAsync"/> contra Postgres, con los ejemplos X-1..X-14 (sin horario:
/// los tiempos son de corrido, el horario lo aplica el agregador). Cada espera se afirma como
/// <c>día hora de inicio = desenlace @ asignado actual</c>, en hora de Bogotá. El periodo es del 5 al 11 de octubre de 2026 y su anterior, del
/// 28 de septiembre al 4 de octubre: el puerto recibe la ventana que se le pida.
/// </summary>
public sealed class MessagingReportWaitsTests
{
    private static readonly DateTimeOffset PreviousStart = Bog(9, 28, 0);
    private static readonly DateTimeOffset CurrentStart = Bog(10, 5, 0);
    private static readonly DateTimeOffset CurrentEnd = Bog(10, 12, 0);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<ReportWaitRow>> WaitsAsync(
        Fixture f, DateTimeOffset? from = null, DateTimeOffset? to = null, ConversationChannel? channel = null)
    {
        using var scope = f.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMessagingReportSource>().WaitsAsync(
            f.Tenant.TenantId, (from ?? PreviousStart).ToUniversalTime(), (to ?? CurrentEnd).ToUniversalTime(), channel, Ct);
    }

    private static string[] Lines(IReadOnlyList<ReportWaitRow> rows, ReportWaitClock clock, params (Guid Id, string Name)[] members)
    {
        string NameOf(Guid? id) => id is null ? "nadie" : members.Single(member => member.Id == id).Name;
        return [.. rows.Where(row => row.Clock == clock).OrderBy(row => row.StartedAt).Select(row =>
        {
            var outcome = row.Outcome switch
            {
                ReportWaitOutcome.Answered => string.Create(CultureInfo.InvariantCulture, $"{(row.EndedAt!.Value - row.StartedAt).TotalSeconds}s {NameOf(row.AnsweredByMemberId)}"),
                ReportWaitOutcome.ResolvedWithoutReply => "resuelta",
                _ => "pendiente",
            };
            var start = row.StartedAt.ToOffset(TimeSpan.FromHours(-5)).ToString("dd HH:mm:ss", CultureInfo.InvariantCulture);
            return $"{start} = {outcome} @ {NameOf(row.AssignedMemberId)}";
        })];
    }

    private static async Task<Guid> TapAsync(Fixture f, Guid conversationId, DateTimeOffset at, Guid quotedMessageId)
    {
        var wamid = $"wamid.{quotedMessageId:N}";
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.messages SET wamid = @w WHERE id = @id", ("w", wamid), ("id", quotedMessageId));
        var tap = await MessageAsync(f, conversationId, at, direction: 1, kind: 10);
        await ExecuteAsync(
            f.ConnectionString, "UPDATE messaging.messages SET reply_to_wamid = @w, reply_to_message_id = @quoted WHERE id = @id",
            ("w", wamid), ("quoted", quotedMessageId), ("id", tap));
        return tap;
    }

    private static Task<Guid> EventAsync(Fixture f, Guid conversationId, DateTimeOffset at, ConversationEvent conversationEvent) =>
        MessageAsync(f, conversationId, at, direction: 3, kind: 13, status: 2, details: ConversationEventJson.Serialize(conversationEvent));

    [Fact]
    public async Task EveryWaitOfAnOpenConversationIsExtracted()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var (pedro, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Pedro Ruiz", "advisor");

        // X-1: abierta desde el 1 de octubre, nunca resuelta. El 5, dos esperas más: E E R R, y E R.
        var conversation = await ConversationAsync(f, "573000000101", Bog(10, 1, 9));
        await InboundAsync(f, conversation, Bog(10, 1, 9));
        await MessageAsync(f, conversation, Bog(10, 1, 9, 3), 2, member: laura);
        await InboundAsync(f, conversation, Bog(10, 5, 9));
        await InboundAsync(f, conversation, Bog(10, 5, 9, 2));
        await MessageAsync(f, conversation, Bog(10, 5, 9, 10), 2, member: laura);
        await MessageAsync(f, conversation, Bog(10, 5, 9, 11), 2, member: laura);
        await InboundAsync(f, conversation, Bog(10, 5, 14));
        await MessageAsync(f, conversation, Bog(10, 5, 14, 30), 2, member: pedro);

        var rows = await WaitsAsync(f);

        string[] expected = ["01 09:00:00 = 180s Laura @ nadie", "05 09:00:00 = 600s Laura @ nadie", "05 14:00:00 = 1800s Pedro @ nadie"];
        Assert.Equal(expected, Lines(rows, ReportWaitClock.AdvisorReply, (laura, "Laura"), (pedro, "Pedro")));
        Assert.Equal(expected, Lines(rows, ReportWaitClock.AnyReply, (laura, "Laura"), (pedro, "Pedro")));
        Assert.All(rows, row => Assert.Equal(f.Connection, row.ConnectionId));

        // Con la ventana del periodo actual sola, lo último antes de ella es una respuesta: la espera del 5 sí es suya.
        Assert.Equal(expected[1..], Lines(await WaitsAsync(f, from: CurrentStart), ReportWaitClock.AdvisorReply, (laura, "Laura"), (pedro, "Pedro")));
    }

    [Fact]
    public async Task ABotReplyClosesOnlyTheAnyReplyClock()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // X-2: el bot contesta dos veces a los 5 s y Laura a los 50 min del primer entrante.
        var bot = await ConversationAsync(f, "573000000102", Bog(10, 6, 9));
        await InboundAsync(f, bot, Bog(10, 6, 9));
        await MessageAsync(f, bot, Bog(10, 6, 9).AddSeconds(5), 2, sentByKind: 2);
        await InboundAsync(f, bot, Bog(10, 6, 9, 10));
        await MessageAsync(f, bot, Bog(10, 6, 9, 10).AddSeconds(5), 2, sentByKind: 2);
        await InboundAsync(f, bot, Bog(10, 6, 9, 20));
        await MessageAsync(f, bot, Bog(10, 6, 9, 50), 2, member: laura);

        // X-10: un eco (sin autor) a los 5 min y Laura a los 30.
        var echo = await ConversationAsync(f, "573000000110", Bog(10, 8, 10));
        await InboundAsync(f, echo, Bog(10, 8, 10));
        await MessageAsync(f, echo, Bog(10, 8, 10, 5), 2);
        await MessageAsync(f, echo, Bog(10, 8, 10, 30), 2, member: laura);

        var rows = await WaitsAsync(f);

        Assert.Equal(
            [
                "06 09:00:00 = 5s nadie @ nadie", "06 09:10:00 = 5s nadie @ nadie", "06 09:20:00 = 1800s Laura @ nadie",
                "08 10:00:00 = 300s nadie @ nadie",
            ],
            Lines(rows, ReportWaitClock.AnyReply, (laura, "Laura")));
        Assert.Equal(
            ["06 09:00:00 = 3000s Laura @ nadie", "08 10:00:00 = 1800s Laura @ nadie"],
            Lines(rows, ReportWaitClock.AdvisorReply, (laura, "Laura")));
    }

    [Fact]
    public async Task ResolvingWithoutReplyingClosesTheWaitWithoutATime()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // X-3: «gracias» después de la respuesta, y Laura resuelve.
        var thanks = await ConversationAsync(f, "573000000103", Bog(10, 6, 10));
        await InboundAsync(f, thanks, Bog(10, 6, 10));
        await MessageAsync(f, thanks, Bog(10, 6, 10, 5), 2, member: laura);
        await InboundAsync(f, thanks, Bog(10, 6, 10, 6));
        await ResolvedAsync(f, thanks, Bog(10, 6, 11), member: laura);

        // El bloque «Resolver» de un chatbot cierra igual; su mensaje anterior ya había cerrado el reloj de cualquier respuesta.
        var chatbot = await ConversationAsync(f, "573000000203", Bog(10, 7, 10));
        await InboundAsync(f, chatbot, Bog(10, 7, 10));
        await MessageAsync(f, chatbot, Bog(10, 7, 10, 1), 2, sentByKind: 2);
        await ResolvedAsync(f, chatbot, Bog(10, 7, 10, 2), chatbot: Guid.CreateVersion7());

        var rows = await WaitsAsync(f);

        Assert.Equal(
            ["06 10:00:00 = 300s Laura @ nadie", "06 10:06:00 = resuelta @ nadie", "07 10:00:00 = 60s nadie @ nadie"],
            Lines(rows, ReportWaitClock.AnyReply, (laura, "Laura")));
        Assert.Equal(
            ["06 10:00:00 = 300s Laura @ nadie", "06 10:06:00 = resuelta @ nadie", "07 10:00:00 = resuelta @ nadie"],
            Lines(rows, ReportWaitClock.AdvisorReply, (laura, "Laura")));
        Assert.All(rows.Where(row => row.Outcome == ReportWaitOutcome.ResolvedWithoutReply), row => Assert.Null(row.AnsweredByMemberId));
    }

    [Fact]
    public async Task AReactionOrASurveyTapDoesNotStartAWait()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        await TemplateAsync(f, "qep_encuesta", "SupportSurvey");
        await TemplateAsync(f, "qep_cotizacion", "Quotation");

        // X-4: después de la respuesta, una reacción.
        var reaction = await ConversationAsync(f, "573000000104", Bog(10, 6, 10));
        await InboundAsync(f, reaction, Bog(10, 6, 10));
        await MessageAsync(f, reaction, Bog(10, 6, 10, 5), 2, member: laura);
        await MessageAsync(f, reaction, Bog(10, 6, 10, 6), direction: 1, kind: 9);
        await ResolvedAsync(f, reaction, Bog(10, 6, 11), member: laura);

        // X-13: el toque de la encuesta no abre espera; el comentario libre que sigue, sí.
        var survey = await ConversationAsync(f, "573000000113", Bog(10, 7, 10));
        await InboundAsync(f, survey, Bog(10, 7, 10));
        await MessageAsync(f, survey, Bog(10, 7, 10, 5), 2, member: laura);
        await TapAsync(f, survey, Bog(10, 7, 11, 1), await TemplateSendAsync(f, survey, Bog(10, 7, 11), laura, "qep_encuesta"));
        await InboundAsync(f, survey, Bog(10, 7, 11, 2));

        // El toque del botón de otra plantilla sí es un cliente que espera.
        var quotation = await ConversationAsync(f, "573000000213", Bog(10, 8, 10));
        await TapAsync(f, quotation, Bog(10, 8, 10, 1), await TemplateSendAsync(f, quotation, Bog(10, 8, 10), laura, "qep_cotizacion"));

        var rows = await WaitsAsync(f);

        string[] expected =
        [
            "06 10:00:00 = 300s Laura @ nadie", "07 10:00:00 = 300s Laura @ nadie", "07 11:02:00 = pendiente @ nadie",
            "08 10:01:00 = pendiente @ nadie",
        ];
        Assert.Equal(expected, Lines(rows, ReportWaitClock.AdvisorReply, (laura, "Laura")));
        Assert.Equal(expected, Lines(rows, ReportWaitClock.AnyReply, (laura, "Laura")));
        Assert.All(rows.Where(row => row.Outcome == ReportWaitOutcome.Pending), row => Assert.Null(row.EndedAt));
    }

    [Fact]
    public async Task AWaitBelongsToThePeriodWhereItStarts()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // X-5: empieza el 4 a las 23:50, sigue escribiendo el 5 y se responde el 5: es del periodo anterior, completa.
        var before = await ConversationAsync(f, "573000000105", Bog(10, 4, 23, 50));
        await InboundAsync(f, before, Bog(10, 4, 23, 50));
        await InboundAsync(f, before, Bog(10, 5, 0, 5));
        await MessageAsync(f, before, Bog(10, 5, 0, 20), 2, member: laura);

        // X-6: empieza el 11 a las 23:50 y se responde el 12, ya fuera de la ventana: es del 11, con su tiempo completo.
        var after = await ConversationAsync(f, "573000000106", Bog(10, 11, 23, 50));
        await InboundAsync(f, after, Bog(10, 11, 23, 50));
        await MessageAsync(f, after, Bog(10, 12, 8), 2, member: laura);

        // Empieza el 11 y la resuelven el 12 sin contestar: la respuesta del 13 ya no es suya.
        var closedAfter = await ConversationAsync(f, "573000000206", Bog(10, 11, 22));
        await InboundAsync(f, closedAfter, Bog(10, 11, 22));
        await ResolvedAsync(f, closedAfter, Bog(10, 12, 9), member: laura);
        await MessageAsync(f, closedAfter, Bog(10, 13, 9), 2, member: laura);

        foreach (var clock in new[] { ReportWaitClock.AdvisorReply, ReportWaitClock.AnyReply })
        {
            Assert.Equal(["04 23:50:00 = 1800s Laura @ nadie"], Lines(await WaitsAsync(f, PreviousStart, CurrentStart), clock, (laura, "Laura")));
            Assert.Equal(
                ["11 22:00:00 = resuelta @ nadie", "11 23:50:00 = 29400s Laura @ nadie"],
                Lines(await WaitsAsync(f, CurrentStart), clock, (laura, "Laura")));
            Assert.Equal(
                ["04 23:50:00 = 1800s Laura @ nadie", "11 22:00:00 = resuelta @ nadie", "11 23:50:00 = 29400s Laura @ nadie"],
                Lines(await WaitsAsync(f), clock, (laura, "Laura")));
        }
    }

    [Fact]
    public async Task AutomaticSendsAndTransfersDoNotCloseAWait()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var (pedro, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Pedro Ruiz", "advisor");
        var campaign = await CampaignAsync(f, laura);
        await TemplateAsync(f, "qep_cobro", "BillingReminder");

        // X-7: sin nada más, asignada hoy a Pedro.
        var pending = await ConversationAsync(f, "573000000107", Bog(10, 11, 12), assigned: pedro);
        await InboundAsync(f, pending, Bog(10, 11, 12));

        // X-8: era de Laura, pasa a Pedro a los 20 min y Pedro responde a los 45: una sola espera.
        var transferred = await ConversationAsync(f, "573000000108", Bog(10, 7, 9), assigned: pedro);
        await InboundAsync(f, transferred, Bog(10, 7, 9));
        await EventAsync(f, transferred, Bog(10, 7, 9, 20), new ConversationEvent(ConversationEventType.Transferred, Actor: laura, Target: pedro, Previous: laura));
        await MessageAsync(f, transferred, Bog(10, 7, 9, 45), 2, member: pedro);

        // X-9: cobro, programado, campaña, fallido y clave de API: nada de eso es respuesta.
        var automatic = await ConversationAsync(f, "573000000109", Bog(10, 8, 9));
        await InboundAsync(f, automatic, Bog(10, 8, 9));
        await TemplateSendAsync(f, automatic, Bog(10, 8, 9, 5), laura, "qep_cobro");
        await ScheduledSendAsync(f, automatic, Bog(10, 8, 9, 6), laura);
        await RecipientAsync(f, campaign, automatic, await MessageAsync(f, automatic, Bog(10, 8, 9, 7), 2, kind: 11, member: laura));
        await MessageAsync(f, automatic, Bog(10, 8, 9, 8), 2, member: laura, status: 4);
        await MessageAsync(f, automatic, Bog(10, 8, 9, 9), 2, sentByKind: 4);
        await MessageAsync(f, automatic, Bog(10, 8, 9, 30), 2, member: laura);

        var rows = await WaitsAsync(f);

        string[] expected =
            ["07 09:00:00 = 2700s Pedro @ Pedro", "08 09:00:00 = 1800s Laura @ nadie", "11 12:00:00 = pendiente @ Pedro"];
        Assert.Equal(expected, Lines(rows, ReportWaitClock.AdvisorReply, (laura, "Laura"), (pedro, "Pedro")));
        Assert.Equal(expected, Lines(rows, ReportWaitClock.AnyReply, (laura, "Laura"), (pedro, "Pedro")));
    }

    [Fact]
    public async Task AReopeningAndItsInboundAtTheSameInstantStartAWait()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // X-11: como la ingesta, el mensaje se inserta antes que su Reopened (id menor) y los dos llevan el mismo created_at.
        var conversation = await ConversationAsync(f, "573000000111", Bog(10, 9, 9));
        await InboundAsync(f, conversation, Bog(10, 9, 9));
        await ResolvedAsync(f, conversation, Bog(10, 9, 10), member: laura);
        var inbound = await MessageAsync(f, conversation, Bog(10, 10, 9), direction: 1);
        var reopened = await EventAsync(f, conversation, Bog(10, 10, 9), new ConversationEvent(ConversationEventType.Reopened));
        Assert.True(string.CompareOrdinal(inbound.ToString(), reopened.ToString()) < 0, "El id del evento tiene que ser mayor que el del mensaje.");
        await MessageAsync(f, conversation, Bog(10, 10, 9, 5), 2, member: laura);

        // Un saliente del mismo instante que el entrante no lo responde (el «>» estricto de las sesiones).
        var tied = await ConversationAsync(f, "573000000211", Bog(10, 10, 15));
        await InboundAsync(f, tied, Bog(10, 10, 15));
        await MessageAsync(f, tied, Bog(10, 10, 15), 2, member: laura);

        var rows = await WaitsAsync(f);

        string[] expected =
            ["09 09:00:00 = resuelta @ nadie", "10 09:00:00 = 300s Laura @ nadie", "10 15:00:00 = pendiente @ nadie"];
        Assert.Equal(expected, Lines(rows, ReportWaitClock.AdvisorReply, (laura, "Laura")));
        Assert.Equal(expected, Lines(rows, ReportWaitClock.AnyReply, (laura, "Laura")));

        // La misma pareja partida por el borde: con la ventana desde las 9:00 del 10, lo último antes es el Resolved.
        Assert.Equal(expected[1..], Lines(await WaitsAsync(f, from: Bog(10, 10, 9)), ReportWaitClock.AdvisorReply, (laura, "Laura")));
    }

    [Fact]
    public async Task ImportedHistoryNeitherStartsNorClosesAWait()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");

        // X-14: historial sin contestar, y una parte tardía (entrante, saliente y cierre) que cae después del entrante en vivo.
        var conversation = await ConversationAsync(f, "573000000114", Bog(10, 8, 8));
        await MarkImportedAsync(f, await MessageAsync(f, conversation, Bog(10, 8, 8), direction: 1));
        await InboundAsync(f, conversation, Bog(10, 8, 9));
        await MarkImportedAsync(f, await MessageAsync(f, conversation, Bog(10, 8, 9, 1), direction: 1));
        await MarkImportedAsync(f, await MessageAsync(f, conversation, Bog(10, 8, 9, 2), 2, member: laura));
        await MarkImportedAsync(f, await ResolvedAsync(f, conversation, Bog(10, 8, 9, 3), member: laura));
        await MessageAsync(f, conversation, Bog(10, 8, 9, 10), 2, member: laura);

        var rows = await WaitsAsync(f);

        Assert.Equal(["08 09:00:00 = 600s Laura @ nadie"], Lines(rows, ReportWaitClock.AdvisorReply, (laura, "Laura")));
        Assert.Equal(["08 09:00:00 = 600s Laura @ nadie"], Lines(rows, ReportWaitClock.AnyReply, (laura, "Laura")));
    }

    [Fact]
    public async Task WaitsRespectTheChannelAndDoNotLeakAcrossTenants()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var mine = await ArrangeAsync(database);
        using var other = await ArrangeAsync(database, line: 2);

        var whatsApp = await ConversationAsync(mine, "573000000121", Bog(10, 6, 9));
        await InboundAsync(mine, whatsApp, Bog(10, 6, 9));
        var instagram = await ConversationAsync(mine, "17841400000000121", Bog(10, 7, 9), instagram: true);
        await InboundAsync(mine, instagram, Bog(10, 7, 9), instagram: true);
        var foreign = await ConversationAsync(other, "573000000122", Bog(10, 8, 9));
        await InboundAsync(other, foreign, Bog(10, 8, 9));

        const ReportWaitClock advisor = ReportWaitClock.AdvisorReply;
        Assert.Equal(["06 09:00:00 = pendiente @ nadie", "07 09:00:00 = pendiente @ nadie"], Lines(await WaitsAsync(mine), advisor));
        Assert.Equal(["06 09:00:00 = pendiente @ nadie"], Lines(await WaitsAsync(mine, channel: ConversationChannel.WhatsApp), advisor));
        var onlyInstagram = await WaitsAsync(mine, channel: ConversationChannel.Instagram);
        Assert.Equal(["07 09:00:00 = pendiente @ nadie"], Lines(onlyInstagram, advisor));
        Assert.All(onlyInstagram, row => Assert.Equal(mine.InstagramConnection, row.ConnectionId));
        Assert.Equal(["08 09:00:00 = pendiente @ nadie"], Lines(await WaitsAsync(other), advisor));
    }
}
