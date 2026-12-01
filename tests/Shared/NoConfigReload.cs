using System.Runtime.CompilerServices;

namespace Qep.Testing;

/// <summary>
/// Ningún host de prueba vigila sus archivos de configuración. Con <c>reloadOnChange</c> (el default de
/// <c>WebApplication.CreateBuilder</c>) cada host abre un <c>FileSystemWatcher</c> sobre el directorio de la app (appsettings*.json,
/// Api.settings*.json) y otro sobre los user-secrets, y nadie los dispone: el <c>PhysicalFileProvider</c> que crea
/// <c>FileConfigurationSource.ResolveFileProvider</c> no es de nadie. En Windows la lectura pendiente del watcher es un handle fuerte
/// que guarda el <c>ExecutionContext</c> del arranque, y ese contexto lleva en un <c>AsyncLocal</c> el <c>HostingListener</c> de
/// <c>WebApplicationFactory</c>, que llega a la fábrica y al host entero: cada host quedaba vivo hasta el fin del proceso aunque la
/// prueba lo dispusiera (un volcado a los 11 minutos de la suite de Wms tenía las 127 fábricas creadas vivas y 4,4 GB en gen 2,
/// 2026-12-01). En macOS, además, un proceso admite 512 streams de FSEvents (precedente en Messaging).
///
/// <para><b>Por qué una variable de entorno.</b> <c>CreateBuilder</c> decide <c>reloadOnChange</c> al agregar los archivos, antes de
/// cualquier hosting startup o <c>ConfigureWebHost</c>; en ese momento su configuración ya trae las variables <c>DOTNET_</c>. El
/// inicializador del módulo la fija antes de que corra cualquier prueba, así que cubre toda fábrica de todo
/// <c>*.IntegrationTests</c> (<c>tests/Directory.Build.props</c>), con o sin pool. Ninguna prueba depende de que la configuración
/// se recargue al cambiar un archivo.</para>
/// </summary>
internal static class NoConfigReload
{
    internal const string Variable = "DOTNET_hostBuilder__reloadConfigOnChange";

    [ModuleInitializer]
#pragma warning disable CA2255 // El ensamblado de pruebas es el ejecutable; el inicializador es el único punto común a todas las fábricas.
    internal static void TurnOff()
#pragma warning restore CA2255
    {
        Environment.SetEnvironmentVariable(Variable, "false");
    }
}
