using System.Text;
using Bootstrapper.Valkey;
using DotNet.Testcontainers.Containers;
using Qep.Tests.Shared;

namespace Bootstrapper.UnitTests.Valkey;

/// <summary>
/// Un Valkey de prueba en puerto aleatorio. Con <c>withProductionAcl</c> carga la misma ACL que el usuario <c>qep</c> tiene
/// en producción (DP-V4 del spec de Valkey). Usa el <c>ContainerBuilder</c> genérico y no <c>Testcontainers.Redis</c>
/// (V2 del plan): la espera de <c>RedisBuilder</c> es un <c>PING</c> sin usuario, que con <c>user default off</c> nunca
/// responde. El Valkey local del developer (<c>localhost:6379</c>) no se toca.
/// </summary>
internal static class ValkeyTestServer
{
    internal const string Image = ValkeyStartup.Image;

    /// <summary>
    /// Tope de operación de los harness. Producción usa 100 ms (<c>ValkeyOptions</c>), pero con la máquina cargada una operación
    /// contra el contenedor tarda más y el gateway la cuenta como respaldo: <c>ASetEntryIsReadBack</c> leía <c>null</c> (medido
    /// 2026-12-02 con 48 procesos de CPU: 41 de 300 lecturas con 100 ms, 0 de 300 con 5000 ms). Las pruebas miden el efecto
    /// en Valkey, no la latencia del contenedor.
    /// </summary>
    internal const int OperationTimeoutMs = 5000;

    /// <summary>
    /// El reloj que ve Valkey en el contenedor alterna entre dos valores separados ~18,8 s cada pocos segundos (medido
    /// 2026-12-02 con <c>TIME</c> contra el reloj del host, también sin carga: offset 0 y -18 766 ms, 12 cambios en 30 s). Un TTL
    /// leído puede salir hasta ese margen más alto de lo escrito, y una clave de menos de ~19 s puede vencer de golpe. Los
    /// topes superiores de TTL de las pruebas suman esto; no cambia lo que prueban (30 días contra 15 min, 60 s, etc.).
    /// </summary>
    internal static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    /// <summary>
    /// <c>ValkeyConnection.StartAsync</c> espera el primer connect sólo <see cref="ValkeyConnection.StartupConnectTimeout"/> (2 s) y
    /// sigue en segundo plano; con la máquina cargada el multiplexer queda sin instalar y el gateway responde <c>NotConnected</c>
    /// (un <c>null</c> en una lectura, un respaldo contado). Los harness esperan acá a que esté conectado antes de operar.
    /// </summary>
    /// <remarks>
    /// Si no conecta en 30 s la falla trae un diagnóstico (<see cref="DiagnoseAsync"/>), una línea por punto, para saber cuál de
    /// tres causas fue (hipótesis del 2026-12-19, sin confirmar): <b>H1</b>, el contenedor murió o se detuvo después de arrancar
    /// (la línea «contenedor» dice un estado distinto de <c>Running</c> y el código de salida; 137 = matado); <b>H2</b>, Valkey
    /// vivo por dentro pero el puerto publicado no llega desde el host (la línea «ping interno» responde PONG y la línea «desde
    /// el host» dice que no respondió); <b>H3</b>, el cliente quedó trabado en el proceso de pruebas con el contenedor y el
    /// puerto sanos (las dos líneas anteriores bien, y la línea «cliente» con un estado del multiplexer que no conecta o con el
    /// thread pool ahogado). El tope de 30 s no se sube: el contenedor estuvo inalcanzable unos 5 minutos seguidos, así que
    /// esperar más sólo habría tardado más.
    /// </remarks>
    internal static Task WaitConnectedAsync(ValkeyConnection connection, IContainer container, CancellationToken ct) =>
        WaitConnectedAsync(
            isConnected: () => connection.Multiplexer is { IsConnected: true },
            diagnose: () => DiagnoseAsync(container, connection, ct),
            TimeSpan.FromSeconds(30),
            ct);

    private static readonly TimeSpan DiagnosisBudget = TimeSpan.FromSeconds(10);

    /// <summary>El núcleo, sin Docker: sondea cada 50 ms y, si vence el tope, falla con el diagnóstico (una sola llamada).</summary>
    internal static async Task WaitConnectedAsync(
        Func<bool> isConnected, Func<Task<string>> diagnose, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!isConnected() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, ct);
        }

        if (isConnected())
        {
            return;
        }

        string diagnosis;
        try
        {
            diagnosis = await diagnose();
        }
        catch (Exception ex)
        {
            diagnosis = $"(no se pudo diagnosticar: {ex.Message})";
        }

        Assert.Fail($"Valkey de prueba no conectó en {timeout.TotalSeconds:0.#} s.\n{diagnosis}");
    }

    /// <summary>
    /// Lo que se sabe del contenedor y del cliente cuando no conectó, en cinco puntos y en este orden: estado del contenedor
    /// (H1), <c>valkey-cli ping</c> interno, <c>PING</c> desde el host (H2), estado del cliente con el thread pool (H3) y el log
    /// del contenedor. Cada punto se lee por su cuenta: uno que falle no tapa a los demás. No imprime la cadena de conexión.
    /// </summary>
    private static async Task<string> DiagnoseAsync(IContainer container, ValkeyConnection connection, CancellationToken ct)
    {
        // Un diagnóstico que se cuelga (Docker no responde) no puede colgar la prueba: tope de 10 s para todo.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(DiagnosisBudget);
        var token = budget.Token;
        var report = new StringBuilder();

        // 1. El contenedor (H1).
        try
        {
            var state = container.State;
            report.Append("contenedor: ").Append(state);
            if (state != TestcontainersStates.Running)
            {
                report.Append(", código de salida ").Append(await container.GetExitCodeAsync(token));
            }
        }
        catch (Exception ex)
        {
            report.Append("contenedor: (no se pudo leer: ").Append(ex.Message).Append(')');
        }

        report.AppendLine();

        // 2. El ping interno, sólo si corre.
        try
        {
            if (container.State == TestcontainersStates.Running)
            {
                var result = await container.ExecAsync(ValkeyStartup.InternalPingCommand, token);
                report.Append("ping interno: código ").Append(result.ExitCode).Append(", salida «")
                    .Append((result.Stdout + result.Stderr).Trim()).Append('»');
            }
            else
            {
                report.Append("ping interno: (el contenedor no corre)");
            }
        }
        catch (Exception ex)
        {
            report.Append("ping interno: (no se pudo ejecutar: ").Append(ex.Message).Append(')');
        }

        report.AppendLine();

        // 3. El PING desde el host (H2), con tope corto.
        try
        {
            await ValkeyStartup.WaitHostReadyAsync(
                container.Hostname, container.GetMappedPublicPort(ValkeyStartup.Port), TimeSpan.FromSeconds(2), token);
            report.Append("desde el host: responde");
        }
        catch (Exception ex)
        {
            report.Append("desde el host: no respondió (").Append(ex.Message).Append(')');
        }

        report.AppendLine();

        // 4. El cliente y el thread pool (H3).
        try
        {
            report.Append("cliente: ").Append(
                connection.Multiplexer is null
                    ? "el connect no terminó (Multiplexer sin instalar)"
                    : connection.Multiplexer.GetStatus());
        }
        catch (Exception ex)
        {
            report.Append("cliente: (no se pudo leer: ").Append(ex.Message).Append(')');
        }

        report.Append("; thread pool: ").Append(ThreadPool.ThreadCount).Append(" hilos, ")
            .Append(ThreadPool.PendingWorkItemCount).Append(" pendientes").AppendLine();

        // 5. El log del contenedor.
        try
        {
            var (stdout, stderr) = await container.GetLogsAsync(ct: token);
            report.Append("log del contenedor:\nstdout:\n").Append(stdout).Append("\nstderr:\n").Append(stderr);
        }
        catch (Exception ex)
        {
            report.Append("log del contenedor: (no se pudo leer: ").Append(ex.Message).Append(')');
        }

        return report.ToString();
    }

    // Valor de prueba, no es un secreto: sólo existe dentro del contenedor efímero.
    internal const string QepPassword = "qep-acl-test";

    // Sólo para leer ACL LOG en las pruebas; no existe en producción y no cambia la línea de qep.
    internal const string AuditorPassword = "auditor-acl-test";

    private const int Port = ValkeyStartup.Port;
    private const string AclPath = "/etc/valkey/users.acl";

    private static readonly string Acl =
        "user default off\n" +
        $"user qep on >{QepPassword} ~qep:* &qep:* +@all -@dangerous -@scripting +info\n" +
        $"user auditor on >{AuditorPassword} ~* &* +@all\n";

    internal static async Task<IContainer> StartAsync(bool withProductionAcl, CancellationToken ct)
    {
        // Con reintento y con el log del contenedor en la excepción si no arranca (ValkeyStartup).
        return await ValkeyStartup.StartAsync(
            () =>
            {
                var builder = ValkeyStartup.NewBuilder();
                return withProductionAcl
                    ? builder
                        .WithResourceMapping(Encoding.UTF8.GetBytes(Acl), AclPath)
                        .WithCommand("valkey-server", "--aclfile", AclPath)
                    : builder;
            },
            ct);
    }

    internal static string AuditorConnectionString(IContainer container) =>
        $"{container.Hostname}:{container.GetMappedPublicPort(Port)},user=auditor,password={AuditorPassword},abortConnect=false";

    internal static string ConnectionString(IContainer container, bool asQep) =>
        $"{container.Hostname}:{container.GetMappedPublicPort(Port)}" +
        (asQep ? $",user=qep,password={QepPassword}" : string.Empty) +
        ",abortConnect=false";
}
