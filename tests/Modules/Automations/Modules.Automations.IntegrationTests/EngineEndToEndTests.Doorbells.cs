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
    /// <summary>
    /// Spec 2026-11-13 (Valkey), D-7; plan P12: con los timbres prendidos el worker real del motor espera hasta su red de seguridad
    /// (15 s) y no su intervalo; el entrante encola en <c>automation_inbox</c>, el interceptor timbra <c>qep:wake:automation</c> al
    /// confirmar y el bot responde mucho antes. <c>InboxPollSeconds = 10</c> (mayor que el plazo de 5 s) deja claro que no fue el intervalo de hoy. En su propia
    /// clase sólo para correr fuera del paralelismo (<see cref="DoorbellRunsAlone"/>); usa los ayudantes de <see cref="EngineEndToEndTests"/>.
    /// </summary>
    [Collection(nameof(DoorbellRunsAlone))]
    public sealed class Doorbells
    {
        [Fact]
        public async Task AnInboundMessageWakesTheBotBeforeTheSafetyNet()
        {
            await using var valkey = await ValkeyTestServer.StartAsync(Ct);
            // Host propio, fuera del pool: espera al worker real del motor, que corre solo con los timbres de Valkey.
            await using var database = await StartDatabaseAsync();
            using var f = await ArrangeAsync(database, settings: new Dictionary<string, string>
            {
                ["Automations:Workers:InboxPollSeconds"] = "10",
                ["Valkey:Enabled"] = "true",
                ["Valkey:Areas:Doorbells"] = "true",
                ["ConnectionStrings:Valkey"] = ValkeyTestServer.ConnectionString(valkey),
            });

            // El worker ya hizo su primera vuelta al arrancar el host. Si su primer SUBSCRIBE no entró a tiempo (el connect de
            // arranque tiene tope de 2 s y la suscripción el de OperationTimeoutMs, y bajo carga de Kiri se vencen), esa vuelta
            // espera el intervalo y se suscribe en la siguiente: respaldo diseñado, no un defecto. La prueba espera a que el worker
            // esté suscrito (el servidor cuenta un suscriptor al canal) y recién entonces mide; sin eso dependía de cuándo conecta.
            await WaitUntilSubscribedAsync(valkey);
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            var stopwatch = Stopwatch.StartNew();
            await InboundAsync(f, "w1", "Hola");

            while (f.Meta.Sends().Count < 2 && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(100, Ct);
            }

            Assert.True(f.Meta.Sends().Count >= 2, $"El bot no respondió en {stopwatch.Elapsed}.");
        }

        // El intervalo (10 s) y la red de seguridad (15 s) son mayores que el plazo de 5 s: una respuesta dentro del plazo sólo
        // puede venir del timbre. El intervalo no es 60 s para que un primer SUBSCRIBE fallido se recupere dentro de la espera.
        private static async Task WaitUntilSubscribedAsync(DotNet.Testcontainers.Containers.IContainer valkey)
        {
            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(30))
            {
                var result = await valkey.ExecAsync(["valkey-cli", "PUBSUB", "NUMSUB", "qep:wake:automation"], Ct);
                var count = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                if (int.TryParse(count, out var subscribers) && subscribers >= 1)
                {
                    return;
                }

                await Task.Delay(200, Ct);
            }

            Assert.Fail("El worker del motor no se suscribió al timbre de automation en 30 s.");
        }
    }
}
