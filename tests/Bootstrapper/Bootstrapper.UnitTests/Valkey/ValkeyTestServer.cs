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
    internal static async Task WaitConnectedAsync(ValkeyConnection connection, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (connection.Multiplexer is not { IsConnected: true } && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, ct);
        }

        Assert.True(connection.Multiplexer is { IsConnected: true }, "Valkey de prueba no conectó en 30 s.");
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
