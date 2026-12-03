using DotNet.Testcontainers.Containers;
using Qep.Tests.Shared;

/// <summary>
/// Un Valkey de prueba sin ACL en puerto aleatorio, compartido por todos los <c>*.IntegrationTests</c> (reemplaza las siete
/// copias idénticas que había, una por proyecto). Está en el espacio global a propósito: cada proyecto lo enlaza y lo llama como
/// <c>ValkeyTestServer</c> sin importar su namespace. <c>Bootstrapper.UnitTests</c> tiene el suyo, con ACL, que lo tapa dentro de
/// su namespace. El Valkey local del developer (<c>localhost:6379</c>) no se toca.
/// </summary>
internal static class ValkeyTestServer
{
    internal static Task<IContainer> StartAsync(CancellationToken ct) =>
        ValkeyStartup.StartAsync(ValkeyStartup.NewBuilder, ct);

    internal static string ConnectionString(IContainer container) =>
        $"{container.Hostname}:{container.GetMappedPublicPort(ValkeyStartup.Port)},abortConnect=false";
}
