using Modules.Messaging.Infrastructure.Persistence.Migrations;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;
using static Modules.Messaging.IntegrationTests.MessagingReportApiTests;

namespace Modules.Messaging.IntegrationTests;

/// <summary>Tarjeta as2US1vM (spec 2026-12-03 § 5): el backfill de <c>MarkAutomaticSupportTexts</c>, corrido contra la base ya migrada. Marca
/// sólo los textos automáticos de Soporte ya guardados: <c>client_id</c> versión 8 y el texto de la encuesta o el de apertura.</summary>
public sealed class MarkAutomaticSupportTextsMigrationTests
{
    private const string SurveyPrompt = "Gracias. Si quieres, cuéntanos en un mensaje por qué elegiste esa opción.";
    private const string Opening =
        "Registramos tu caso SOP-000127 (Petición). Fecha límite de respuesta: 15/12/2026. Consulta su estado en https://soporte.test/x/consultar?radicado=SOP-000127 con la clave 482913.";

    [Fact]
    public async Task TheBackfillMarksOnlyTheVersion8SupportTextsAndRunsTwiceTheSame()
    {
        // Host propio, fuera del pool: la prueba deriva el host, que fija el reloj (WithTestClock).
        await using var database = await StartDatabaseAsync();
        using var f = await ArrangeAsync(database);
        var (laura, _) = await SeedMemberAsync(f.ConnectionString, f.Tenant.TenantId, "Laura Gómez", "advisor");
        var conversation = await ConversationAsync(f, "573000000141", Bog(10, 5, 9));

        var survey = await TextAsync(f, conversation, laura, SurveyPrompt, Version8());
        var opening = await TextAsync(f, conversation, laura, Opening, Version8());
        // Una respuesta de asesor que copió el texto (v7, el id de su fila) y un texto de la bandeja (v4, randomUUID de la pantalla): no.
        var copied = await TextAsync(f, conversation, laura, SurveyPrompt, Guid.CreateVersion7());
        var inbox = await TextAsync(f, conversation, laura, Opening, Guid.NewGuid());
        // Un v8 importado no es un envío de QEP: no.
        var imported = await TextAsync(f, conversation, laura, SurveyPrompt, Version8());
        await MarkImportedAsync(f, imported);
        // Un v8 con details ya puestos no se pisa.
        var withDetails = await TextAsync(f, conversation, laura, SurveyPrompt, Version8());
        await ExecuteAsync(f.ConnectionString, """UPDATE messaging.messages SET details = '{"other":1}'::jsonb WHERE id = @id""", ("id", withDetails));

        var first = await ExecuteAsync(f.ConnectionString, MarkAutomaticSupportTexts.BackfillSql);
        var second = await ExecuteAsync(f.ConnectionString, MarkAutomaticSupportTexts.BackfillSql);

        Assert.Equal(2, first);
        Assert.Equal(0, second);
        Assert.Equal("SupportSurveyPrompt", await AutomaticAsync(f, survey));
        Assert.Equal("SupportOpening", await AutomaticAsync(f, opening));
        Assert.Equal("-", await AutomaticAsync(f, copied));
        Assert.Equal("-", await AutomaticAsync(f, inbox));
        Assert.Equal("-", await AutomaticAsync(f, imported));
        Assert.Equal("""{"other": 1}""", await ScalarAsync<string>(f.ConnectionString,
            "SELECT details::text FROM messaging.messages WHERE id = @id", ("id", withDetails)));
    }

    /// <summary>Un id versión 8 armado como <c>SupportSurveyPrompt.ClientIdFor</c>: versión en <c>bytes[7]</c>, variante en <c>bytes[8]</c>.</summary>
    private static Guid Version8()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    private static async Task<Guid> TextAsync(Fixture f, Guid conversation, Guid member, string text, Guid clientId)
    {
        var id = await MessageAsync(f, conversation, Bog(10, 5, 9, 1), 2, member: member);
        await ExecuteAsync(f.ConnectionString, "UPDATE messaging.messages SET text = @text, client_id = @client WHERE id = @id",
            ("text", text), ("client", clientId), ("id", id));
        return id;
    }

    private static Task<string> AutomaticAsync(Fixture f, Guid id) =>
        ScalarAsync<string>(f.ConnectionString, "SELECT coalesce(details->>'automatic', '-') FROM messaging.messages WHERE id = @id", ("id", id));
}
