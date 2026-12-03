using System.Net;
using static Modules.Automations.IntegrationTests.AutomationsApiHarness;

namespace Modules.Automations.IntegrationTests;

/// <summary>Owner, 2026-12-02 (D-14 corregida del spec 2026-10-26): el asesor que resolvió no se queda con la conversación cuando el cliente
/// la reabre; el bot de la conexión la atiende.</summary>
public sealed partial class EngineEndToEndTests
{
    [Fact]
    public async Task AConversationTakenAndResolvedByAnAdvisorStartsANewRunWhenTheCustomerReopensIt()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        using var f = await ArrangeAsync(database);
        await InboundAsync(f, "w1", "Hola");
        await DrainAutomationsAsync(f.Host);
        Assert.Equal(HttpStatusCode.OK, (await ConversationActionAsync(f, "take")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConversationActionAsync(f, "resolve")).StatusCode);

        // Las señales ReleaseRun del asesor siguen sin procesar cuando entra el mensaje: van antes en la cola y cierran la corrida vieja.
        await InboundAsync(f, "w2", "Hola otra vez");
        await DrainAutomationsAsync(f.Host);

        Assert.Equal("Open|Active|", await ConversationAsync(f, "status || '|' || automation_status || '|' || coalesce(assigned_member_id::text, '')"));
        Assert.Equal("started,started", await OutcomesAsync(f));
        Assert.Equal("Interrupted,Waiting", await RunsAsync(f));
        Assert.Equal(4, f.Meta.Sends().Count);
    }
}
