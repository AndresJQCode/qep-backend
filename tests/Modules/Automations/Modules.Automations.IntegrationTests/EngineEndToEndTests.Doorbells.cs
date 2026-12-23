using System.Diagnostics;
using static Modules.Automations.IntegrationTests.AutomationsApiHarness;

namespace Modules.Automations.IntegrationTests;

/// <summary>La prueba del timbre corre sola (<see cref="EngineEndToEndTests.Doorbells"/>): mide que el worker real del motor responda en
/// 5 s, y con los hosts del pool trabajando al lado a todo hilo ese plazo dependía de la carga de la máquina (roja en la corrida
/// completa del 2026-11-30, verde sola).</summary>
[CollectionDefinition(nameof(DoorbellRunsAlone), DisableParallelization = true)]
public sealed class DoorbellRunsAlone;

public sealed partial class EngineEndToEndTests
{
    private const string SecondWaId = "573009998877";

    /// <summary>
    /// Spec 2026-11-13 (Valkey), D-7; plan P12: con los timbres prendidos el worker real del motor espera hasta su red de seguridad
    /// (15 s) y no su intervalo; el entrante encola en <c>automation_inbox</c>, el interceptor timbra <c>qep:wake:automation</c> al
    /// confirmar y el bot responde mucho antes. En su propia clase sólo para correr fuera del paralelismo
    /// (<see cref="DoorbellRunsAlone"/>); usa los ayudantes de <see cref="EngineEndToEndTests"/>.
    /// </summary>
    [Collection(nameof(DoorbellRunsAlone))]
    public sealed class Doorbells
    {
        private static readonly TimeSpan WarmUpDeadline = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

        [Fact]
        public async Task AnInboundMessageWakesTheBotBeforeTheSafetyNet()
        {
            await using var valkey = await ValkeyTestServer.StartAsync(Ct);
            // Host propio, fuera del pool: espera al worker real del motor, que corre solo con los timbres de Valkey.
            // InboxPollSeconds = 20: mayor que el plazo de la medida (5 s), así que el intervalo no puede explicar la respuesta.
            await using var database = await StartDatabaseAsync();
            using var f = await ArrangeAsync(database, settings: new Dictionary<string, string>
            {
                ["Automations:Workers:InboxPollSeconds"] = "20",
                ["Valkey:Enabled"] = "true",
                ["Valkey:Areas:Doorbells"] = "true",
                ["ConnectionStrings:Valkey"] = ValkeyTestServer.ConnectionString(valkey),
            });

            // Calentamiento: el primer entrante sincroniza al worker. Si su primera vuelta llegó a esperar antes de que terminara
            // la suscripción (Listen la lanzó y sigue en curso), esa llamada la termina durante la espera, que dura el intervalo
            // completo; pasado éste el worker procesa la fila. El worker sólo se suscribe él mismo si la de Listen falló. Lo mismo
            // pasa si Valkey aún no ha conectado: WaitAsync espera el intervalo. Si ya estaba suscrito, lo despierta el timbre. Las
            // dos son legítimas, así que el plazo es largo (más que el intervalo más el arranque) y no se mide nada todavía.
            await InboundAsync(f, "w1", "Hola");
            await WaitForSendsAsync(f, 2, WarmUpDeadline, "calentamiento");
            // El envío ocurre antes de que la unidad de trabajo confirme la fila: se espera a que quede confirmada para que la
            // vuelta no siga en curso al medir (un verde falso, porque el segundo entrante lo recogería esa misma vuelta).
            await WaitForOutcomesAsync(f, "started", WarmUpDeadline, "calentamiento");

            // El worker procesó la fila y la confirmó: ya sólo le queda el último reclamo, vacío, de la vuelta, tras el cual vuelve a
            // esperar ya suscrito, con la red de seguridad (15 s) recién reiniciada y el intervalo (20 s) sin usarse. Los 2 s dejan
            // que acabe ese reclamo vacío: un entrante que llegara con él en curso lo recogería esa misma vuelta, sin timbre. El
            // segundo contacto se mide con un plazo (5 s) menor que la red y que el intervalo: sólo el timbre puede responder dentro
            // de él.
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
            await InboundAsync(f, "w2", "Hola", waId: SecondWaId);
            await WaitForSendsAsync(f, 4, Deadline, "medida");
        }

        private static async Task WaitForOutcomesAsync(Fixture f, string expected, TimeSpan deadline, string phase)
        {
            var stopwatch = Stopwatch.StartNew();
            var outcomes = await OutcomesAsync(f);
            while (outcomes != expected && stopwatch.Elapsed < deadline)
            {
                await Task.Delay(100, Ct);
                outcomes = await OutcomesAsync(f);
            }

            Assert.True(outcomes == expected, $"La fila no quedó confirmada como «{expected}» en {stopwatch.Elapsed} ({phase}): «{outcomes}».");
        }

        private static async Task WaitForSendsAsync(Fixture f, int expected, TimeSpan deadline, string phase)
        {
            var stopwatch = Stopwatch.StartNew();
            while (f.Meta.Sends().Count < expected && stopwatch.Elapsed < deadline)
            {
                await Task.Delay(100, Ct);
            }

            Assert.True(f.Meta.Sends().Count >= expected, $"El bot no respondió en {stopwatch.Elapsed} ({phase}).");
        }
    }
}
