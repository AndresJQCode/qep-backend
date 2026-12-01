using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// El host de prueba no vigila sus archivos de configuración. Con <c>reloadOnChange</c> cada host deja un <c>FileSystemWatcher</c>
/// sobre los user-secrets y el directorio de la app que nadie dispone, y en Windows su lectura pendiente guarda el
/// <c>ExecutionContext</c> del arranque, que lleva el <c>HostingListener</c> de <c>WebApplicationFactory</c>: el host entero queda
/// enraizado aunque la prueba lo disponga. Un volcado a los 11 minutos de la suite tenía las 127 fábricas creadas vivas y 4,4 GB en
/// gen 2 (2026-12-01).
/// </summary>
public sealed class QepApiFactoryTests
{
    [Fact]
    public async Task TheHostDoesNotWatchItsConfigurationFiles()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;

        var configuration = (IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>();
        var files = configuration.Providers.OfType<FileConfigurationProvider>().ToList();

        Assert.NotEmpty(files);
        Assert.Empty(files.Where(provider => provider.Source.ReloadOnChange).Select(provider => provider.Source.Path));
    }
}
